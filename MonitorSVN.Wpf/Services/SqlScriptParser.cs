using System.Text;
using System.Text.RegularExpressions;

namespace MonitorSVN.Services;

/// <summary>
/// Um comando de um script. <see cref="Table"/>, <see cref="Column"/> e <see cref="Type"/> so vem preenchidos para
/// <c>ALTER TABLE t ADD [COLUMN] c tipo</c>, o unico comando que da para conferir na estrutura do banco.
/// </summary>
public sealed record SqlCommand(string Text, string? Table = null, string? Column = null, string? Type = null)
{
    public bool IsAddColumn => Table is not null;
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
    private static readonly Regex Delimiter = new(@"^\s*DELIMITER\b", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);
    private static readonly Regex MultiAlter = new(@",\s*(ADD|MODIFY|CHANGE|DROP|ALTER|RENAME)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex AddColumn = new(
        @"^\s*ALTER\s+TABLE\s+(?:IF\s+EXISTS\s+)?(?:`?\w+`?\.)?`?(?<t>\w+)`?\s+ADD\s+(?<col>COLUMN\s+)?(?:IF\s+NOT\s+EXISTS\s+)?`?(?<c>\w+)`?\s+(?<type>\w+(?:\s*\([^)]*\))?(?:\s+UNSIGNED)?)",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly HashSet<string> NotColumns = new(StringComparer.OrdinalIgnoreCase)
        { "INDEX", "KEY", "CONSTRAINT", "PRIMARY", "UNIQUE", "FOREIGN", "FULLTEXT", "SPATIAL", "CHECK", "PARTITION", "PERIOD" };

    /// <summary>Divide o script em comandos (por ponto e virgula fora de texto e de comentario). Comentarios ficam no comando que os segue.</summary>
    public static List<SqlCommand> Parse(string script)
    {
        var result = new List<SqlCommand>();
        // procedures/triggers mudam o delimitador: nao da para separar com seguranca, vira um comando so
        if (Delimiter.IsMatch(script))
        {
            if (StripComments(script).Trim().Length > 0) result.Add(new SqlCommand(script.Trim()));
            return result;
        }

        var sb = new StringBuilder();
        void Flush()
        {
            var text = sb.ToString().Trim();
            sb.Clear();
            if (StripComments(text).Trim().Trim(';').Trim().Length == 0) return;   // so comentario
            result.Add(Classify(text));
        }

        for (var i = 0; i < script.Length; i++)
        {
            var c = script[i];
            var next = i + 1 < script.Length ? script[i + 1] : '\0';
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
            else if (c == ';')
            {
                sb.Append(c);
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

    private static SqlCommand Classify(string text)
    {
        var clean = StripComments(text);
        if (MultiAlter.IsMatch(clean)) return new SqlCommand(text);
        var m = AddColumn.Match(clean);
        if (!m.Success) return new SqlCommand(text);
        var col = m.Groups["c"].Value;
        if (!m.Groups["col"].Success && NotColumns.Contains(col)) return new SqlCommand(text);
        return new SqlCommand(text, m.Groups["t"].Value, col, Regex.Replace(m.Groups["type"].Value.Trim(), @"\s+", " "));
    }
}
