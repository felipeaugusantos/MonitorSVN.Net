using System.Text;
using System.Text.RegularExpressions;

namespace MonitorSVN.Services;

/// <summary>Tipo de comando que da para conferir na estrutura do banco. Os demais sao <see cref="Other"/>.</summary>
public enum SqlKind
{
    Other, AddColumn, ModifyColumn, ChangeColumn, DropColumn,
    CreateTable, DropTable, CreateIndex, DropIndex, CreateRoutine, DropRoutine,
    AddForeignKey, AddPrimaryKey, AddCheck, DropConstraint
}

/// <summary>Chave estrangeira lida de um ADD CONSTRAINT ... FOREIGN KEY. As regras vem vazias quando o script nao as escreve.</summary>
public sealed record ForeignKeyDef(IReadOnlyList<string> Columns, string RefTable, IReadOnlyList<string> RefColumns, string OnUpdate, string OnDelete);

/// <summary>
/// Um comando de um script. <see cref="Table"/> e <see cref="Column"/> (nova coluna, no CHANGE) e <see cref="Type"/> valem
/// para os comandos de coluna; <see cref="Name"/> e o indice, a rotina ou a coluna antiga (CHANGE);
/// <see cref="ObjectType"/> e PROCEDURE, FUNCTION, TRIGGER ou VIEW.
/// </summary>
public sealed record SqlCommand(string Text, string? Table = null, string? Column = null, string? Type = null)
{
    public SqlKind Kind { get; init; } = SqlKind.Other;
    public string? Name { get; init; }
    public string? ObjectType { get; init; }
    /// <summary>Delimitador do comando quando o script usa DELIMITER (procedures, triggers); null = ponto e virgula.</summary>
    public string? Delimiter { get; init; }
    /// <summary>Colunas declaradas num CREATE TABLE (nome e tipo); vazio quando nao da para ler (LIKE, AS SELECT).</summary>
    public IReadOnlyList<(string Name, string Type, string Definition)> Columns { get; init; } = Array.Empty<(string, string, string)>();
    /// <summary>Definicao completa da coluna num ADD COLUMN ("c DECIMAL(12,2) DEFAULT 0"), usada nas sugestoes.</summary>
    public string? Definition { get; init; }
    /// <summary>Dados da chave estrangeira (AddForeignKey).</summary>
    public ForeignKeyDef? ForeignKey { get; init; }
    /// <summary>Colunas da chave primaria (AddPrimaryKey).</summary>
    public IReadOnlyList<string> KeyColumns { get; init; } = Array.Empty<string>();

    public bool IsAddColumn => Kind == SqlKind.AddColumn;
    public bool IsCheckable => Kind != SqlKind.Other;

    /// <summary>Primeira linha do comando sem os comentarios, para mostrar na tela.</summary>
    public string Preview
    {
        get
        {
            var s = SqlScriptParser.StripComments(Text).Trim();
            var line = s.Split('\n')[0].Trim();
            return line.Length > 140 ? line[..140] + "…" : line;
        }
    }
}

public static class SqlScriptParser
{
    private const string Db = @"(?:`?\w+`?\.)?";
    private const string TypeRx = @"(?<type>\w+(?:\s*\([^)]*\))?(?:\s+UNSIGNED)?)";
    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled;

    private static readonly Regex DelimiterLine = new(@"\GDELIMITER[ \t]+(\S+)[ \t]*(?:\r?\n|$)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Lead = new(@"^(?<lead>(?:\s|--[^\n]*\n|#[^\n]*\n|/\*.*?\*/)*)ALTER\b", Opt);

    private static readonly Regex Alter = new($@"^\s*ALTER\s+TABLE\s+(?:IF\s+EXISTS\s+)?{Db}`?(?<t>\w+)`?\s+(?<rest>.*?)\s*;?\s*$", Opt);
    private static readonly Regex CreateTable = new($@"^\s*CREATE\s+(?:TEMPORARY\s+)?TABLE\s+(?:IF\s+NOT\s+EXISTS\s+)?{Db}`?(?<t>\w+)`?", Opt);
    private static readonly Regex DropTable = new($@"^\s*DROP\s+TABLE\s+(?:IF\s+EXISTS\s+)?{Db}`?(?<t>\w+)`?\s*;?\s*$", Opt);
    private static readonly Regex CreateIndex = new($@"^\s*CREATE\s+(?:UNIQUE\s+|FULLTEXT\s+|SPATIAL\s+)?INDEX\s+`?(?<n>\w+)`?\s+(?:USING\s+\w+\s+)?ON\s+{Db}`?(?<t>\w+)`?", Opt);
    private static readonly Regex DropIndex = new($@"^\s*DROP\s+INDEX\s+`?(?<n>\w+)`?\s+ON\s+{Db}`?(?<t>\w+)`?\s*;?\s*$", Opt);
    private static readonly Regex CreateRoutine = new(
        $@"^\s*CREATE\s+(?:OR\s+REPLACE\s+)?(?:DEFINER\s*=\s*\S+\s+)?(?:(?:ALGORITHM\s*=\s*\w+|SQL\s+SECURITY\s+\w+)\s+)*(?<k>PROCEDURE|FUNCTION|TRIGGER|VIEW)\s+(?:IF\s+NOT\s+EXISTS\s+)?{Db}`?(?<n>\w+)`?", Opt);
    private static readonly Regex DropRoutine = new($@"^\s*DROP\s+(?<k>PROCEDURE|FUNCTION|TRIGGER|VIEW)\s+(?:IF\s+EXISTS\s+)?{Db}`?(?<n>\w+)`?\s*;?\s*$", Opt);

    // clausulas de um ALTER TABLE
    private static readonly Regex AddIndexClause = new(@"^ADD\s+(?:(?:UNIQUE|FULLTEXT|SPATIAL)\s+(?:(?:INDEX|KEY)\s+)?|(?:INDEX|KEY)\s+)`?(?<n>\w+)`?\s*\(", Opt);
    private static readonly Regex AddClause = new($@"^ADD\s+(?<col>COLUMN\s+)?(?:IF\s+NOT\s+EXISTS\s+)?(?<def>`?(?<c>\w+)`?\s+{TypeRx}.*)$", Opt);
    private static readonly Regex ModifyClause = new($@"^MODIFY\s+(?:COLUMN\s+)?(?:IF\s+EXISTS\s+)?`?(?<c>\w+)`?\s+{TypeRx}", Opt);
    private static readonly Regex ChangeClause = new($@"^CHANGE\s+(?:COLUMN\s+)?(?:IF\s+EXISTS\s+)?`?(?<o>\w+)`?\s+`?(?<c>\w+)`?\s+{TypeRx}", Opt);
    private static readonly Regex DropColumnClause = new(@"^DROP\s+(?:COLUMN\s+)?(?:IF\s+EXISTS\s+)?`?(?<c>\w+)`?$", Opt);
    private const string ConstraintName = @"(?:CONSTRAINT\s+(?:(?!FOREIGN\b|PRIMARY\b|UNIQUE\b|CHECK\b)`?(?<n>\w+)`?\s+)?)?";
    private static readonly Regex FkClause = new($@"^ADD\s+{ConstraintName}FOREIGN\s+KEY\s*(?:`?(?<ix>\w+)`?\s*)?\((?<cols>[^)]*)\)\s*REFERENCES\s+{Db}`?(?<rt>\w+)`?\s*\((?<rcols>[^)]*)\)(?<rest>.*)$", Opt);
    private static readonly Regex PkClause = new($@"^ADD\s+{ConstraintName}PRIMARY\s+KEY\s*(?:USING\s+\w+\s*)?\((?<cols>(?:[^()]|\(\d+\))*)\)", Opt);
    private static readonly Regex UniqueConstraintClause = new(@"^ADD\s+CONSTRAINT\s+`?(?<n>\w+)`?\s+UNIQUE\s*(?:(?:KEY|INDEX)\s*)?(?:`?(?<ix>\w+)`?\s*)?\(", Opt);
    private static readonly Regex CheckClause = new(@"^ADD\s+CONSTRAINT\s+`?(?<n>\w+)`?\s+CHECK\s*\(", Opt);
    private static readonly Regex DropConstraintClause = new(@"^DROP\s+(?:FOREIGN\s+KEY|CONSTRAINT)\s+(?:IF\s+EXISTS\s+)?`?(?<n>\w+)`?$", Opt);
    private static readonly Regex DropPkClause = new(@"^DROP\s+PRIMARY\s+KEY$", Opt);
    private static readonly Regex OnDelete = new(@"\bON\s+DELETE\s+(?<a>RESTRICT|CASCADE|SET\s+NULL|NO\s+ACTION|SET\s+DEFAULT)", Opt);
    private static readonly Regex OnUpdate = new(@"\bON\s+UPDATE\s+(?<a>RESTRICT|CASCADE|SET\s+NULL|NO\s+ACTION|SET\s+DEFAULT)", Opt);

    /// <summary>Texto entre parenteses que comeca em <paramref name="from"/> (pula espacos antes do "("); null se nao houver.</summary>
    private static string? ParenAt(string s, int from)
    {
        var i = from;
        while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        if (i >= s.Length || s[i] != '(') return null;
        var depth = 0;
        for (var j = i; j < s.Length; j++)
        {
            if (s[j] == '(') depth++;
            else if (s[j] == ')' && --depth == 0) return s[(i + 1)..j];
        }
        return null;
    }

    private static List<string> ColList(string s) =>
        s.Split(',').Select(x => Regex.Replace(x.Trim(), @"\s*\(\d+\)|\s+(ASC|DESC)$", "", RegexOptions.IgnoreCase).Trim().Trim('`'))
         .Where(x => x.Length > 0).ToList();

    private static readonly Regex DropIndexClause = new(@"^DROP\s+(?:INDEX|KEY)\s+`?(?<n>\w+)`?$", Opt);

    private static readonly HashSet<string> NotColumns = new(StringComparer.OrdinalIgnoreCase)
        { "INDEX", "KEY", "CONSTRAINT", "PRIMARY", "UNIQUE", "FOREIGN", "FULLTEXT", "SPATIAL", "CHECK", "PARTITION", "PERIOD", "COLUMN" };

    /// <summary>
    /// Divide o script em comandos (pelo delimitador, fora de texto e de comentario; respeita DELIMITER). Comentarios ficam
    /// no comando que os segue. Um ALTER TABLE com varias clausulas vira um comando por clausula.
    /// </summary>
    public static List<SqlCommand> Parse(string script)
    {
        var result = new List<SqlCommand>();
        var sb = new StringBuilder();
        var delim = ";";

        void Flush()
        {
            var text = sb.ToString().Trim();
            sb.Clear();
            if (StripComments(text).Trim().Trim(';').Trim().Length == 0) return;   // so comentario
            result.AddRange(Classify(text, delim == ";" ? null : delim));
        }

        for (var i = 0; i < script.Length; i++)
        {
            var c = script[i];
            var next = i + 1 < script.Length ? script[i + 1] : '\0';
            if ((c == 'D' || c == 'd') && (i == 0 || script[i - 1] == '\n') && StripComments(sb.ToString()).Trim().Length == 0)
            {
                var d = DelimiterLine.Match(script, i);
                if (d.Success) { delim = d.Groups[1].Value; i += d.Length - 1; continue; }
            }
            if (c == '-' && next == '-' || c == '#')
            {
                while (i < script.Length && script[i] != '\n') sb.Append(script[i++]);
                if (i < script.Length) sb.Append('\n');
            }
            else if (c == '/' && next == '*')
            {
                var end = script.IndexOf("*/", i + 2, StringComparison.Ordinal);
                end = end < 0 ? script.Length : end + 2;
                sb.Append(script, i, end - i);
                i = end - 1;
            }
            else if (c is '\'' or '"' or '`')
            {
                sb.Append(c);
                for (i++; i < script.Length; i++)
                {
                    sb.Append(script[i]);
                    if (script[i] == '\\' && c != '`' && i + 1 < script.Length) { sb.Append(script[++i]); continue; }
                    if (script[i] == c)
                    {
                        if (i + 1 < script.Length && script[i + 1] == c) { sb.Append(script[++i]); continue; }   // aspas dobradas
                        break;
                    }
                }
            }
            else if (string.CompareOrdinal(script, i, delim, 0, delim.Length) == 0)
            {
                if (delim == ";") sb.Append(';');
                i += delim.Length - 1;
                Flush();
            }
            else sb.Append(c);
        }
        Flush();
        return result;
    }

    public static string StripComments(string sql)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < sql.Length; i++)
        {
            var c = sql[i];
            var next = i + 1 < sql.Length ? sql[i + 1] : '\0';
            if (c == '-' && next == '-' || c == '#') { while (i < sql.Length && sql[i] != '\n') i++; sb.Append('\n'); }
            else if (c == '/' && next == '*')
            {
                var end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? sql.Length : end + 1;
                sb.Append(' ');
            }
            else if (c is '\'' or '"' or '`')
            {
                sb.Append(c);
                for (i++; i < sql.Length; i++)
                {
                    sb.Append(sql[i]);
                    if (sql[i] == '\\' && c != '`' && i + 1 < sql.Length) { sb.Append(sql[++i]); continue; }
                    if (sql[i] == c) { if (i + 1 < sql.Length && sql[i + 1] == c) { sb.Append(sql[++i]); continue; } break; }
                }
            }
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private static string Clean(string s) => Regex.Replace(s.Trim(), @"\s+", " ");

    private static List<SqlCommand> Classify(string text, string? delimiter)
    {
        var clean = StripComments(text);
        SqlCommand One(SqlCommand c) => c with { Delimiter = delimiter };
        List<SqlCommand> Single(SqlCommand c) => new() { One(c) };

        Match m;
        if ((m = CreateRoutine.Match(clean)).Success)
            return Single(new SqlCommand(text) { Kind = SqlKind.CreateRoutine, ObjectType = m.Groups["k"].Value.ToUpperInvariant(), Name = m.Groups["n"].Value });
        if ((m = DropRoutine.Match(clean)).Success)
            return Single(new SqlCommand(text) { Kind = SqlKind.DropRoutine, ObjectType = m.Groups["k"].Value.ToUpperInvariant(), Name = m.Groups["n"].Value });
        if ((m = CreateTable.Match(clean)).Success)
            return Single(new SqlCommand(text, m.Groups["t"].Value) { Kind = SqlKind.CreateTable, Columns = ReadColumns(clean, m.Index + m.Length) });
        if ((m = DropTable.Match(clean)).Success)
            return Single(new SqlCommand(text, m.Groups["t"].Value) { Kind = SqlKind.DropTable });
        if ((m = CreateIndex.Match(clean)).Success)
            return Single(new SqlCommand(text, m.Groups["t"].Value)
            {
                Kind = SqlKind.CreateIndex, Name = m.Groups["n"].Value,
                KeyColumns = ParenAt(clean, m.Index + m.Length) is { } ixCols ? ColList(ixCols) : Array.Empty<string>()
            });
        if ((m = DropIndex.Match(clean)).Success)
            return Single(new SqlCommand(text, m.Groups["t"].Value) { Kind = SqlKind.DropIndex, Name = m.Groups["n"].Value });

        m = Alter.Match(clean);
        if (!m.Success) return Single(new SqlCommand(text));
        var table = m.Groups["t"].Value;
        var clauses = SplitTopLevel(m.Groups["rest"].Value);
        var parsed = clauses.Select(c => ParseClause(table, c, text)).ToList();
        if (parsed.Count == 0 || parsed.Any(p => p is null)) return Single(new SqlCommand(text));
        if (parsed.Count == 1) return Single(parsed[0]! with { Text = text });

        // varias clausulas: um comando por clausula (os comentarios do inicio ficam no primeiro)
        var lead = Lead.Match(text) is { Success: true } l ? l.Groups["lead"].Value : "";
        var list = new List<SqlCommand>();
        for (var i = 0; i < parsed.Count; i++)
            list.Add(One(parsed[i]! with { Text = (i == 0 ? lead : "") + $"ALTER TABLE {table} {Clean(clauses[i])};" }));
        return list;
    }

    private static readonly Regex ColumnDef = new($@"^`?(?<c>\w+)`?\s+{TypeRx}", Opt);
    private static readonly HashSet<string> TableItems = new(StringComparer.OrdinalIgnoreCase)
        { "PRIMARY", "KEY", "INDEX", "UNIQUE", "CONSTRAINT", "FOREIGN", "FULLTEXT", "SPATIAL", "CHECK", "PERIOD", "LIKE" };

    /// <summary>Colunas entre os parenteses do CREATE TABLE (a partir de <paramref name="from"/>, logo depois do nome da tabela).</summary>
    private static List<(string Name, string Type, string Definition)> ReadColumns(string clean, int from)
    {
        var cols = new List<(string, string, string)>();
        var open = from;
        while (open < clean.Length && char.IsWhiteSpace(clean[open])) open++;
        if (open >= clean.Length || clean[open] != '(') return cols;   // CREATE TABLE a LIKE b / AS SELECT
        var depth = 0;
        var close = -1;
        for (var i = open; i < clean.Length && close < 0; i++)
        {
            var c = clean[i];
            if (c is '\'' or '"' or '`')
            {
                for (i++; i < clean.Length; i++)
                {
                    if (clean[i] == '\\' && c != '`') { i++; continue; }
                    if (clean[i] == c) { if (i + 1 < clean.Length && clean[i + 1] == c) { i++; continue; } break; }
                }
            }
            else if (c == '(') depth++;
            else if (c == ')' && --depth == 0) close = i;
        }
        if (close < 0) return cols;
        foreach (var def in SplitTopLevel(clean.Substring(open + 1, close - open - 1)))
        {
            var d = Clean(def);
            var m = ColumnDef.Match(d);
            if (!m.Success || TableItems.Contains(m.Groups["c"].Value)) continue;
            cols.Add((m.Groups["c"].Value, Clean(m.Groups["type"].Value), d));
        }
        return cols;
    }

    /// <summary>Separa por virgula fora de parenteses e de texto.</summary>
    private static List<string> SplitTopLevel(string s)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        var depth = 0;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c is '\'' or '"' or '`')
            {
                sb.Append(c);
                for (i++; i < s.Length; i++)
                {
                    sb.Append(s[i]);
                    if (s[i] == '\\' && c != '`' && i + 1 < s.Length) { sb.Append(s[++i]); continue; }
                    if (s[i] == c) { if (i + 1 < s.Length && s[i + 1] == c) { sb.Append(s[++i]); continue; } break; }
                }
                continue;
            }
            if (c == '(') depth++;
            else if (c == ')') depth--;
            if (c == ',' && depth == 0) { parts.Add(sb.ToString().Trim()); sb.Clear(); }
            else sb.Append(c);
        }
        if (sb.ToString().Trim().Length > 0) parts.Add(sb.ToString().Trim());
        return parts;
    }

    private static SqlCommand? ParseClause(string table, string clause, string text)
    {
        clause = Clean(clause);
        Match m;
        if ((m = FkClause.Match(clause)).Success)
        {
            var rest = m.Groups["rest"].Value;
            var def = new ForeignKeyDef(ColList(m.Groups["cols"].Value), m.Groups["rt"].Value, ColList(m.Groups["rcols"].Value),
                OnUpdate.Match(rest) is { Success: true } u ? Clean(u.Groups["a"].Value).ToUpperInvariant() : "",
                OnDelete.Match(rest) is { Success: true } d ? Clean(d.Groups["a"].Value).ToUpperInvariant() : "");
            return new SqlCommand(text, table) { Kind = SqlKind.AddForeignKey, Name = m.Groups["n"].Success ? m.Groups["n"].Value : null, ForeignKey = def };
        }
        if ((m = PkClause.Match(clause)).Success)
            return new SqlCommand(text, table) { Kind = SqlKind.AddPrimaryKey, Name = "PRIMARY", KeyColumns = ColList(m.Groups["cols"].Value) };
        if ((m = UniqueConstraintClause.Match(clause)).Success)
            return new SqlCommand(text, table)
            {
                Kind = SqlKind.CreateIndex, Name = m.Groups["ix"].Success ? m.Groups["ix"].Value : m.Groups["n"].Value,
                KeyColumns = ParenAt(clause, m.Index + m.Length - 1) is { } ucols ? ColList(ucols) : Array.Empty<string>()
            };
        if ((m = CheckClause.Match(clause)).Success)
            return new SqlCommand(text, table) { Kind = SqlKind.AddCheck, Name = m.Groups["n"].Value };
        if ((m = DropConstraintClause.Match(clause)).Success)
            return new SqlCommand(text, table) { Kind = SqlKind.DropConstraint, Name = m.Groups["n"].Value };
        if (DropPkClause.IsMatch(clause))
            return new SqlCommand(text, table) { Kind = SqlKind.DropConstraint, Name = "PRIMARY" };
        if ((m = AddIndexClause.Match(clause)).Success)
        {
            var n = m.Groups["n"].Value;
            return n.Equals("KEY", StringComparison.OrdinalIgnoreCase) || n.Equals("INDEX", StringComparison.OrdinalIgnoreCase)
                ? null : new SqlCommand(text, table)
                {
                    Kind = SqlKind.CreateIndex, Name = n,
                    KeyColumns = ParenAt(clause, m.Index + m.Length - 1) is { } icols ? ColList(icols) : Array.Empty<string>()
                };
        }
        if ((m = AddClause.Match(clause)).Success)
        {
            var col = m.Groups["c"].Value;
            if (!m.Groups["col"].Success && NotColumns.Contains(col)) return null;
            return new SqlCommand(text, table, col, Clean(m.Groups["type"].Value)) { Kind = SqlKind.AddColumn, Definition = m.Groups["def"].Value.Trim() };
        }
        if ((m = ModifyClause.Match(clause)).Success)
            return new SqlCommand(text, table, m.Groups["c"].Value, Clean(m.Groups["type"].Value)) { Kind = SqlKind.ModifyColumn };
        if ((m = ChangeClause.Match(clause)).Success)
            return new SqlCommand(text, table, m.Groups["c"].Value, Clean(m.Groups["type"].Value)) { Kind = SqlKind.ChangeColumn, Name = m.Groups["o"].Value };
        if ((m = DropIndexClause.Match(clause)).Success)
            return new SqlCommand(text, table) { Kind = SqlKind.DropIndex, Name = m.Groups["n"].Value };
        if ((m = DropColumnClause.Match(clause)).Success && !NotColumns.Contains(m.Groups["c"].Value))
            return new SqlCommand(text, table, m.Groups["c"].Value) { Kind = SqlKind.DropColumn };
        return null;
    }
}
