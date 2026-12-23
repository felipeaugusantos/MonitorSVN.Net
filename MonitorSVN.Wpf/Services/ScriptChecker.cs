using System.Text;
using System.Text.RegularExpressions;

namespace MonitorSVN.Services;

/// <summary>Estrutura de um banco: colunas (tabela -> coluna -> COLUMN_TYPE, como "decimal(12,2)"), indices e rotinas.</summary>
/// <summary>Chave estrangeira como esta no banco.</summary>
public sealed record ForeignKeyInfo(string Name, List<string> Columns, string RefTable, List<string> RefColumns, string UpdateRule, string DeleteRule);

/// <summary>NULL/NOT NULL e DEFAULT de uma coluna, como estao no banco.</summary>
public sealed record ColumnMeta(bool Nullable, string? Default);

public sealed class DbSchema
{
    /// <summary>tabela -> coluna -> NULL e DEFAULT (so usado quando se pede para comparar isso).</summary>
    public Dictionary<string, Dictionary<string, ColumnMeta>> Metas { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void AddMeta(string table, string column, bool nullable, string? defaultValue)
    {
        if (!Metas.TryGetValue(table, out var d)) Metas[table] = d = new Dictionary<string, ColumnMeta>(StringComparer.OrdinalIgnoreCase);
        d[column] = new ColumnMeta(nullable, defaultValue);
    }

    /// <summary>tabela -> nome da constraint -> tipo (PRIMARY KEY, FOREIGN KEY, UNIQUE, CHECK).</summary>
    public Dictionary<string, Dictionary<string, string>> Constraints { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<ForeignKeyInfo>> ForeignKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, List<string>> PrimaryKeys { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void AddConstraint(string table, string name, string type)
    {
        if (!Constraints.TryGetValue(table, out var d)) Constraints[table] = d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        d[name] = type;
    }

    /// <summary>Acrescenta uma coluna a uma chave estrangeira (chamar na ordem das colunas).</summary>
    public void AddForeignKeyColumn(string table, string name, string column, string refTable, string refColumn, string updateRule, string deleteRule)
    {
        if (!ForeignKeys.TryGetValue(table, out var list)) ForeignKeys[table] = list = new List<ForeignKeyInfo>();
        var fk = list.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
        if (fk is null) list.Add(fk = new ForeignKeyInfo(name, new List<string>(), refTable, new List<string>(), updateRule, deleteRule));
        fk.Columns.Add(column);
        fk.RefColumns.Add(refColumn);
    }

    public void AddPrimaryKeyColumn(string table, string column)
    {
        if (!PrimaryKeys.TryGetValue(table, out var l)) PrimaryKeys[table] = l = new List<string>();
        l.Add(column);
    }

    public Dictionary<string, Dictionary<string, string>> Tables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, HashSet<string>> Indexes { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>"procedure:nome", "function:nome", "trigger:nome" ou "view:nome" -> corpo (null quando o banco nao informa).</summary>
    public Dictionary<string, string?> Objects { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void Add(string table, string column, string type)
    {
        if (!Tables.TryGetValue(table, out var cols)) { Tables[table] = cols = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); Canonical[table] = table; }
        cols[column] = type;
    }

    /// <summary>tabela -> indice -> colunas na ordem do indice.</summary>
    public Dictionary<string, Dictionary<string, List<string>>> IndexColumns { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void AddIndexColumn(string table, string index, string column)
    {
        if (!IndexColumns.TryGetValue(table, out var d)) IndexColumns[table] = d = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (!d.TryGetValue(index, out var l)) d[index] = l = new List<string>();
        l.Add(column);
    }

    /// <summary>Nome da tabela como o banco guarda (para montar os SELECT da conferencia de dados).</summary>
    public Dictionary<string, string> Canonical { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void AddIndex(string table, string index)
    {
        if (!Indexes.TryGetValue(table, out var set)) Indexes[table] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        set.Add(index);
    }

    public void AddObject(string objectType, string name, string? body) => Objects[$"{objectType.ToLowerInvariant()}:{name}"] = body;
}

public enum CmdState { Exists, Missing, Diverges, Unverifiable }

public sealed record CheckedCommand(SqlCommand Cmd, CmdState State, string Detail)
{
    /// <summary>Nome do script que ja leva este mesmo comando no .sql unico (o comando nao entra de novo).</summary>
    public string? RepeatedOf { get; set; }

    /// <summary>Para o CSV por comando: o que o comando mexe (tabela.coluna, indice, rotina), o tipo que o script pede e o que o banco tem.</summary>
    public string Object { get; init; } = "";
    public string Expected { get; init; } = "";
    public string Actual { get; init; } = "";

    /// <summary>Comandos que consertariam o que diverge (ALTER ... MODIFY/ADD, DROP + CREATE). Nunca entram sozinhos no .sql: so se o usuario pedir.</summary>
    public IReadOnlyList<SqlCommand> Suggestions { get; init; } = Array.Empty<SqlCommand>();

    /// <summary>A tabela do comando nao existe no banco modelo (o comando falharia ao rodar).</summary>
    public bool NoTableInDb { get; init; }

    /// <summary>Um CREATE TABLE anterior (neste ou em outro script da lista) cria a tabela: rodando em ordem, o comando funciona.</summary>
    public bool CreatedEarlier { get; set; }

    public bool TableAbsent => State == CmdState.Missing && NoTableInDb && !CreatedEarlier;

    /// <summary>Quando diverge: o tipo da divergencia (tipo, tamanho, sinal, NULL/DEFAULT, chave, corpo...). Serve para filtrar a tela.</summary>
    public string DivergenceKind { get; init; } = "";

    /// <summary>A divergencia e so de NULL/NOT NULL ou DEFAULT (o tipo esta certo).</summary>
    public bool AttrDiff { get; init; }

    /// <summary>Aviso quando o comando apaga ou altera dados em massa (DROP TABLE/COLUMN, DELETE, TRUNCATE, UPDATE sem WHERE); null = sem aviso.</summary>
    public string? Danger { get; init; }

    public string StateText => RepeatedOf is not null ? "Repetido" : TableAbsent ? "Tabela ausente" : State switch
    {
        CmdState.Exists => "Já existe",
        CmdState.Missing => "Falta",
        CmdState.Diverges => "Diverge",
        _ => "Não verificável"
    };

    /// <summary>Entra no .sql: falta, e nao e repeticao de comando de outro script.</summary>
    public bool PendingMissing => State == CmdState.Missing && RepeatedOf is null && !TableAbsent;

    /// <summary>Comando em tabela que nao existe no banco e que nenhum CREATE TABLE da lista cria: nao entra no .sql (so como comentario).</summary>
    public bool PendingTableAbsent => TableAbsent && RepeatedOf is null;
    public bool PendingUnverifiable => State == CmdState.Unverifiable && RepeatedOf is null;
}

/// <summary>Resultado da conferencia de um script com o banco.</summary>
public sealed class ScriptCheck
{
    public List<CheckedCommand> Commands { get; init; } = new();

    public int Count(CmdState s) => Commands.Count(c => c.State == s);
    public int Repeated => Commands.Count(c => c.RepeatedOf is not null);
    public bool HasSuggestions => Commands.Any(c => c.Suggestions.Count > 0);

    /// <summary>Comandos destrutivos que ainda rodariam (os ja aplicados ou repetidos nao contam).</summary>
    public int DangerCount => Commands.Count(c => c.Danger is not null && (c.PendingMissing || c.PendingUnverifiable));

    public string StatusText =>
        Commands.Count == 0 ? "Vazio"
        : Commands.Any(c => c.PendingMissing) ? "Rodar"
        : Commands.Any(c => c.PendingTableAbsent) ? "Tabela ausente"
        : Count(CmdState.Missing) > 0 ? "Repetido"
        : Count(CmdState.Diverges) > 0 ? "Divergente"
        : Count(CmdState.Unverifiable) > 0 ? "Não verificável"
        : "Já aplicado";

    /// <summary>Entra no .sql unico: falta algo (que outro script ainda nao leva) ou, se pedido, tem comando que nao da para conferir.</summary>
    public bool NeedsRun(bool includeUnverifiable = true) =>
        Commands.Any(c => c.PendingMissing) || (includeUnverifiable && Commands.Any(c => c.PendingUnverifiable));

    public string Summary
    {
        get
        {
            if (Commands.Count == 0) return "sem comandos";
            var parts = new List<string>();
            void Add(CmdState s, string text) { var n = Commands.Count(c => c.State == s && c.RepeatedOf is null); if (n > 0) parts.Add($"{n} {text}"); }
            Add(CmdState.Exists, "já existem");
            var missing = Commands.Count(c => c.State == CmdState.Missing && c.RepeatedOf is null && !c.TableAbsent);
            if (missing > 0) parts.Add($"{missing} faltam");
            var absent = Commands.Count(c => c.PendingTableAbsent);
            if (absent > 0) parts.Add($"{absent} em tabela que não existe no banco");
            Add(CmdState.Diverges, "divergem");
            Add(CmdState.Unverifiable, "não verificáveis");
            if (Repeated > 0) parts.Add($"{Repeated} repetidos em outro script");
            if (DangerCount > 0) parts.Add($"⚠ {DangerCount} destrutivo(s)");
            return $"{Commands.Count} comando(s): " + string.Join(", ", parts);
        }
    }
}

/// <summary>Confere os comandos de um script com a estrutura do banco modelo (so leitura).</summary>
public static class ScriptChecker
{
    public static ScriptCheck Check(string scriptText, DbSchema schema, bool strictAttrs = false, DataQuery? probe = null)
    {
        var check = new ScriptCheck();
        var cmds = SqlScriptParser.Parse(scriptText);
        for (var i = 0; i < cmds.Count; i++)
        {
            var c = CheckCommand(cmds[i], schema, strictAttrs, probe);
            // DROP seguido do CREATE do mesmo objeto (padrao de "recriar"): o DROP sozinho apagaria o que o CREATE excluido manteria
            if (IsDrop(cmds[i].Kind) && i + 1 < cmds.Count && SameObject(cmds[i], cmds[i + 1]))
            {
                var create = CheckCommand(cmds[i + 1], schema, strictAttrs, probe);
                c = new CheckedCommand(cmds[i], create.State, "Segue o CREATE logo abaixo: " + create.Detail)
                    { NoTableInDb = create.NoTableInDb, DivergenceKind = create.DivergenceKind, Danger = SqlDanger.Of(cmds[i]) };
            }
            check.Commands.Add(c);
        }
        return check;
    }

    private static bool IsDrop(SqlKind k) => k is SqlKind.DropTable or SqlKind.DropRoutine or SqlKind.DropIndex or SqlKind.DropColumn or SqlKind.DropConstraint;

    private static bool Eq(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool SameObject(SqlCommand drop, SqlCommand next) => drop.Kind switch
    {
        SqlKind.DropTable => next.Kind == SqlKind.CreateTable && Eq(drop.Table, next.Table),
        SqlKind.DropRoutine => next.Kind == SqlKind.CreateRoutine && drop.ObjectType == next.ObjectType && Eq(drop.Name, next.Name),
        SqlKind.DropIndex => next.Kind == SqlKind.CreateIndex && Eq(drop.Table, next.Table) && Eq(drop.Name, next.Name),
        SqlKind.DropColumn => next.Kind == SqlKind.AddColumn && Eq(drop.Table, next.Table) && Eq(drop.Column, next.Column),
        SqlKind.DropConstraint => Eq(drop.Table, next.Table) && Eq(drop.Name, next.Name) &&
                                  next.Kind is SqlKind.AddForeignKey or SqlKind.AddPrimaryKey or SqlKind.AddCheck or SqlKind.CreateIndex,
        _ => false
    };

    private static CheckedCommand R(SqlCommand c, CmdState s, string d) => new(c, s, d);

    public static CheckedCommand CheckCommand(SqlCommand cmd, DbSchema schema, bool strictAttrs = false, DataQuery? probe = null)
    {
        var r = CheckCore(cmd, schema);
        // INSERT/UPDATE/DELETE: com acesso ao banco, confere os dados por SELECT (so leitura)
        if (probe is not null && cmd.Kind == SqlKind.Other && r.State == CmdState.Unverifiable)
            r = DataChecker.Check(cmd, schema, probe) ?? r;
        var obj = cmd.Kind switch
        {
            SqlKind.AddColumn or SqlKind.ModifyColumn or SqlKind.ChangeColumn or SqlKind.DropColumn => $"{cmd.Table}.{cmd.Column}",
            SqlKind.CreateTable or SqlKind.DropTable => cmd.Table ?? "",
            SqlKind.CreateRoutine or SqlKind.DropRoutine => $"{cmd.ObjectType} {cmd.Name}",
            SqlKind.Other => "",
            _ => $"{cmd.Table}.{cmd.Name}"
        };
        string exp = "", act = "";
        if (cmd.Kind is SqlKind.AddColumn or SqlKind.ModifyColumn or SqlKind.ChangeColumn)
        {
            exp = cmd.Type ?? "";
            if (schema.Tables.TryGetValue(cmd.Table!, out var cols) && cols.TryGetValue(cmd.Column!, out var a)) act = a;
        }
        else if (cmd.Kind == SqlKind.AddPrimaryKey)
        {
            exp = Cols(cmd.KeyColumns);
            if (schema.PrimaryKeys.TryGetValue(cmd.Table!, out var pk)) act = Cols(pk);
        }
        // coluna/indice/constraint em tabela que nao existe: falharia ao rodar (diferente de "falta a coluna" numa tabela que existe)
        var noTable = r.State == CmdState.Missing && !string.IsNullOrEmpty(cmd.Table) && !schema.Tables.ContainsKey(cmd.Table) &&
                      cmd.Kind is SqlKind.AddColumn or SqlKind.ModifyColumn or SqlKind.ChangeColumn or SqlKind.CreateIndex
                          or SqlKind.AddForeignKey or SqlKind.AddPrimaryKey or SqlKind.AddCheck;
        var result = r with
        {
            Object = obj.Length > 0 ? obj : r.Object, Expected = exp.Length > 0 ? exp : r.Expected, Actual = act.Length > 0 ? act : r.Actual,
            NoTableInDb = noTable, Danger = SqlDanger.Of(cmd)
        };
        if (strictAttrs) result = ApplyAttrs(cmd, schema, result);
        if (result.State == CmdState.Diverges) result = result with { DivergenceKind = DivergenceOf(cmd, result) };
        return result;
    }

    // ---- NULL / DEFAULT (opcional) ----

    private sealed record Attrs(bool Nullable, bool HasDefault, string? Default);

    private static readonly Regex TypeHead = new(@"^\w+\s*(\((?:[^()']|'[^']*')*\))?", RegexOptions.Compiled);
    private static readonly Regex CommentClause = new(@"\bCOMMENT\s+'(?:[^']|'')*'", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex StringLit = new(@"'(?:[^']|'')*'", RegexOptions.Compiled);
    private static readonly Regex DefaultClause = new(@"\bDEFAULT\s+(?<v>'(?:[^']|'')*'|\((?:[^()]|\([^()]*\))*\)|[^\s,;]+(?:\(\))?)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>O que vem depois do tipo na definicao da coluna (NOT NULL, DEFAULT...), ou null se nao achar.</summary>
    private static string? AttrTail(SqlCommand cmd)
    {
        var text = SqlScriptParser.StripComments(cmd.Text);
        var old = cmd.Kind == SqlKind.ChangeColumn && !string.IsNullOrEmpty(cmd.Name) ? $@"`?{Regex.Escape(cmd.Name)}`?\s+" : "";
        var rx = new Regex($@"\b(?:ADD|MODIFY|CHANGE)\s+(?:COLUMN\s+)?{old}`?{Regex.Escape(cmd.Column!)}`?\s+(?<tail>.*)$",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var m = rx.Match(text);
        if (!m.Success) return null;
        var tail = m.Groups["tail"].Value.Trim().TrimEnd(';');
        var head = TypeHead.Match(tail);
        return head.Success ? tail[head.Length..] : null;
    }

    private static Attrs ParseAttrs(string tail)
    {
        tail = CommentClause.Replace(tail, "");
        var noStr = StringLit.Replace(tail, "''");
        var notNull = Regex.IsMatch(noStr, @"\bNOT\s+NULL\b", RegexOptions.IgnoreCase) || Regex.IsMatch(noStr, @"\bPRIMARY\s+KEY\b", RegexOptions.IgnoreCase);
        var m = DefaultClause.Match(tail);
        return new Attrs(!notNull, m.Success, m.Success ? m.Groups["v"].Value : null);
    }

    private static string? NormDefault(string? s)
    {
        if (s is null) return null;
        var t = s.Trim();
        if (t.Equals("NULL", StringComparison.OrdinalIgnoreCase)) return null;
        while (t.Length >= 2 && t[0] == '(' && t[^1] == ')') t = t[1..^1].Trim();
        if (t.Length >= 2 && t[0] == '\'' && t[^1] == '\'') t = t[1..^1].Replace("''", "'");
        if (t.EndsWith("()")) t = t[..^2];
        return t;
    }

    private static bool DefaultEq(string? a, string? b)
    {
        if (a is null || b is null) return a is null && b is null;
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        if (decimal.TryParse(a, System.Globalization.NumberStyles.Float, ci, out var x) && decimal.TryParse(b, System.Globalization.NumberStyles.Float, ci, out var y)) return x == y;
        return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static string Show(string? d) => d is null ? "NULL (sem valor)" : d.Length == 0 ? "'' (vazio)" : d;

    /// <summary>Com a opcao ligada: coluna que existe com o tipo certo mas com NULL/DEFAULT diferente do script.</summary>
    private static CheckedCommand ApplyAttrs(SqlCommand cmd, DbSchema schema, CheckedCommand r)
    {
        if (r.State != CmdState.Exists || cmd.Kind is not (SqlKind.AddColumn or SqlKind.ModifyColumn or SqlKind.ChangeColumn)) return r;
        if (!schema.Metas.TryGetValue(cmd.Table!, out var metas) || !metas.TryGetValue(cmd.Column!, out var meta)) return r;
        if (AttrTail(cmd) is not { } tail) return r;
        var want = ParseAttrs(tail);
        var diffs = new List<string>();
        if (want.Nullable != meta.Nullable)
            diffs.Add(meta.Nullable ? "o banco aceita NULL e o script pede NOT NULL" : "o banco é NOT NULL e o script aceita NULL");
        if (want.HasDefault && !DefaultEq(NormDefault(want.Default), NormDefault(meta.Default)))
            diffs.Add($"DEFAULT no banco: {Show(NormDefault(meta.Default))}; no script: {Show(NormDefault(want.Default))}");
        if (diffs.Count == 0) return r;
        var actualType = schema.Tables[cmd.Table!][cmd.Column!];
        var exp = $"{cmd.Type} {(want.Nullable ? "NULL" : "NOT NULL")}" + (want.HasDefault ? $" DEFAULT {want.Default}" : "");
        var act = $"{actualType} {(meta.Nullable ? "NULL" : "NOT NULL")} DEFAULT {meta.Default ?? "NULL"}";
        var detail = $"{cmd.Table}.{cmd.Column} tem o tipo certo, mas {string.Join("; ", diffs)}.";
        if (cmd.Kind == SqlKind.AddColumn)
            return r with
            {
                State = CmdState.Diverges, Detail = detail, Expected = exp, Actual = act, AttrDiff = true,
                Suggestions = cmd.Definition is { Length: > 0 } ? new[] { new SqlCommand($"ALTER TABLE {cmd.Table} MODIFY COLUMN {cmd.Definition};") } : Array.Empty<SqlCommand>()
            };
        // MODIFY/CHANGE do script ainda mudaria a coluna: falta rodar
        return r with { State = CmdState.Missing, Detail = detail + " O script ainda muda a coluna.", Expected = exp, Actual = act, AttrDiff = true };
    }

    /// <summary>Classifica a divergencia, para filtrar a tela por tipo.</summary>
    private static string DivergenceOf(SqlCommand cmd, CheckedCommand r)
    {
        if (r.AttrDiff) return "NULL / DEFAULT";
        switch (cmd.Kind)
        {
            case SqlKind.AddColumn or SqlKind.ModifyColumn or SqlKind.ChangeColumn:
                if (r.Expected.Length == 0 || r.Actual.Length == 0) return "Tipo diferente";
                var (eb, ea, eu) = Split(r.Expected);
                var (ab, aa, au) = Split(r.Actual);
                if (eb != ab) return "Tipo diferente";
                if (eu != au) return "Sinal (unsigned)";
                return "Tamanho / precisão";
            case SqlKind.AddForeignKey: return "Chave estrangeira";
            case SqlKind.AddPrimaryKey: return "Chave primária";
            case SqlKind.CreateRoutine: return "Corpo de procedure/função/trigger";
            case SqlKind.CreateTable: return "Colunas da tabela";
            case SqlKind.CreateIndex: return "Colunas do índice";
            case SqlKind.Other: return "Dados (INSERT parcial)";
            default: return "Outra";
        }
    }

    /// <summary>Tabelas que faltam no banco e que os comandos pendentes dependem, agrupadas (tela: botao Tabelas ausentes).</summary>
    public static List<MissingTable> MissingTables(IEnumerable<ScriptRow> rows)
    {
        var live = rows.Where(r => !r.Duplicate && r.RunMark is null && r.Check is not null).ToList();
        var result = new Dictionary<(string Db, string Table), MissingTable>();
        foreach (var r in live)
            foreach (var c in r.Check!.Commands.Where(c => c.PendingTableAbsent))
            {
                var key = (r.Database ?? "", c.Cmd.Table!.ToUpperInvariant());
                if (!result.TryGetValue(key, out var mt)) result[key] = mt = new MissingTable(r.Database ?? "", c.Cmd.Table!, 0, new List<string>(), null);
                mt.Commands++;
                if (!mt.Scripts.Contains(r.Name)) mt.Scripts.Add(r.Name);
            }
        foreach (var mt in result.Values)
            mt.CreatedBy = live.Where(r => (r.Database ?? "") == mt.Database)
                .FirstOrDefault(r => r.Check!.Commands.Any(c => c.Cmd.Kind == SqlKind.CreateTable && Eq(c.Cmd.Table, mt.Table)))?.Name;
        return result.Values.OrderBy(m => m.Database, StringComparer.OrdinalIgnoreCase).ThenByDescending(m => m.Commands).ThenBy(m => m.Table, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Relatorio das tabelas ausentes. Com <paramref name="creates"/> (busca em todas as versoes) diz onde esta o CREATE TABLE;
    /// as tabelas de historico (DEL_xxx, xxx_DEL), em geral criadas pelo sistema, ficam numa secao a parte.
    /// </summary>
    public static string DescribeMissingTables(IReadOnlyList<MissingTable> list, IReadOnlyList<TableCreate>? creates = null)
    {
        if (list.Count == 0) return "Nenhum comando depende de tabela que não existe no banco.";
        var sb = new StringBuilder();
        var normal = list.Where(m => !m.IsHistory).ToList();
        var history = list.Where(m => m.IsHistory).ToList();
        sb.Append($"{list.Count} tabela(s) que não existem no banco e que {list.Sum(m => m.Commands)} comando(s) pendente(s) usam");
        if (history.Count > 0) sb.Append($" ({normal.Count} comum(ns) e {history.Count} provável(is) de histórico)");
        sb.Append(":\r\n\r\n");

        void Item(MissingTable m)
        {
            var scripts = m.Scripts.Count <= 6 ? string.Join(", ", m.Scripts) : string.Join(", ", m.Scripts.Take(6)) + $" e mais {m.Scripts.Count - 6}";
            sb.Append($"{(m.Database.Length > 0 ? $"[{m.Database}] " : "")}{m.Table}: {m.Commands} comando(s) em {m.Scripts.Count} script(s) ({scripts})\r\n");
            var found = creates?.Where(c => Eq(c.Table, m.Table)).ToList();
            if (m.CreatedBy is not null)
                sb.Append($"        O CREATE TABLE está em {m.CreatedBy}, mas só depois destes comandos na ordem da lista (ou o banco já devia tê-la).\r\n");
            else if (found is { Count: > 0 })
                sb.Append($"        O CREATE TABLE está em {found[0].Script} (versão {found[0].Version}), fora desta varredura"
                          + (found.Count > 1 ? $"; também em {found.Count - 1} outro(s) script(s)" : "") + ". Veja o alerta de CREATE TABLE.\r\n");
            else if (creates is not null)
                sb.Append("        Nenhum script de nenhuma versão da pasta cria essa tabela: o banco modelo está desatualizado ou ela é criada pelo sistema.\r\n");
            else
                sb.Append("        Nenhum script da lista cria essa tabela: o banco modelo está desatualizado ou falta um CREATE TABLE.\r\n");
        }
        foreach (var m in normal) Item(m);
        if (history.Count > 0)
        {
            sb.Append("\r\n--- Prováveis tabelas de histórico (DEL_* e *_DEL): o sistema costuma criá-las sozinho ---\r\n\r\n");
            foreach (var m in history) Item(m);
        }
        return sb.ToString();
    }

    private static CheckedCommand CheckCore(SqlCommand cmd, DbSchema schema)
    {
        switch (cmd.Kind)
        {
            case SqlKind.AddColumn:
            {
                if (!schema.Tables.TryGetValue(cmd.Table!, out var cols)) return R(cmd, CmdState.Missing, $"A tabela {cmd.Table} não existe no banco.");
                if (!cols.TryGetValue(cmd.Column!, out var actual)) return R(cmd, CmdState.Missing, $"A coluna {cmd.Table}.{cmd.Column} não existe.");
                return TypeMatches(cmd.Type!, actual)
                    ? R(cmd, CmdState.Exists, $"{cmd.Table}.{cmd.Column} já existe como {actual}.")
                    : R(cmd, CmdState.Diverges, $"{cmd.Table}.{cmd.Column} existe como {actual}, mas o script pede {cmd.Type}.")
                        with { Suggestions = new[] { new SqlCommand($"ALTER TABLE {cmd.Table} MODIFY COLUMN {cmd.Definition};") } };
            }
            case SqlKind.ModifyColumn:
                return CheckModify(cmd, cmd.Column!, schema);
            case SqlKind.ChangeColumn:
            {
                if (string.Equals(cmd.Name, cmd.Column, StringComparison.OrdinalIgnoreCase)) return CheckModify(cmd, cmd.Column!, schema);
                if (!schema.Tables.TryGetValue(cmd.Table!, out var cols)) return R(cmd, CmdState.Missing, $"A tabela {cmd.Table} não existe no banco.");
                if (cols.TryGetValue(cmd.Column!, out var actual))
                    return TypeMatches(cmd.Type!, actual)
                        ? R(cmd, CmdState.Exists, $"{cmd.Table}.{cmd.Column} já existe como {actual} (renomeada).")
                        : R(cmd, CmdState.Diverges, $"{cmd.Table}.{cmd.Column} já existe como {actual}, mas o script pede {cmd.Type}.");
                return cols.ContainsKey(cmd.Name!)
                    ? R(cmd, CmdState.Missing, $"A coluna {cmd.Table}.{cmd.Name} ainda tem o nome antigo.")
                    : R(cmd, CmdState.Missing, $"Nem {cmd.Table}.{cmd.Name} nem {cmd.Table}.{cmd.Column} existem.");
            }
            case SqlKind.DropColumn:
            {
                if (!schema.Tables.TryGetValue(cmd.Table!, out var cols)) return R(cmd, CmdState.Exists, $"A tabela {cmd.Table} não existe: nada a remover.");
                return cols.ContainsKey(cmd.Column!)
                    ? R(cmd, CmdState.Missing, $"A coluna {cmd.Table}.{cmd.Column} ainda existe.")
                    : R(cmd, CmdState.Exists, $"A coluna {cmd.Table}.{cmd.Column} já foi removida.");
            }
            case SqlKind.CreateTable:
                return CheckCreateTable(cmd, schema);
            case SqlKind.DropTable:
                return schema.Tables.ContainsKey(cmd.Table!)
                    ? R(cmd, CmdState.Missing, $"A tabela {cmd.Table} ainda existe.")
                    : R(cmd, CmdState.Exists, $"A tabela {cmd.Table} já não existe.");
            case SqlKind.CreateIndex:
                if (!schema.Tables.ContainsKey(cmd.Table!)) return R(cmd, CmdState.Missing, $"A tabela {cmd.Table} não existe no banco.");
                if (!HasIndex(schema, cmd.Table!, cmd.Name!)) return R(cmd, CmdState.Missing, $"O índice {cmd.Name} não existe em {cmd.Table}.");
                if (cmd.KeyColumns.Count > 0 && schema.IndexColumns.TryGetValue(cmd.Table!, out var ixs) && ixs.TryGetValue(cmd.Name!, out var have) && !SameList(have, cmd.KeyColumns))
                    return R(cmd, CmdState.Diverges, $"O índice {cmd.Name} existe em {cmd.Table} com as colunas {Cols(have)}, mas o script pede {Cols(cmd.KeyColumns)}.")
                        with { Expected = Cols(cmd.KeyColumns), Actual = Cols(have), Object = $"{cmd.Table}.{cmd.Name}",
                               Suggestions = new[] { new SqlCommand($"ALTER TABLE {cmd.Table} DROP INDEX {cmd.Name};"), cmd } };
                return R(cmd, CmdState.Exists, $"O índice {cmd.Name} já existe em {cmd.Table}.");
            case SqlKind.DropIndex:
                return schema.Tables.ContainsKey(cmd.Table!) && HasIndex(schema, cmd.Table!, cmd.Name!)
                    ? R(cmd, CmdState.Missing, $"O índice {cmd.Name} ainda existe em {cmd.Table}.")
                    : R(cmd, CmdState.Exists, $"O índice {cmd.Name} já não existe em {cmd.Table}.");
            case SqlKind.AddForeignKey:
                return CheckForeignKey(cmd, schema);
            case SqlKind.AddPrimaryKey:
                return CheckPrimaryKey(cmd, schema);
            case SqlKind.AddCheck:
                if (!schema.Tables.ContainsKey(cmd.Table!)) return R(cmd, CmdState.Missing, $"A tabela {cmd.Table} não existe no banco.");
                return schema.Constraints.TryGetValue(cmd.Table!, out var cks) && cks.ContainsKey(cmd.Name!)
                    ? R(cmd, CmdState.Exists, $"A constraint {cmd.Name} já existe em {cmd.Table} (a condição não é comparada).")
                    : R(cmd, CmdState.Missing, $"A constraint {cmd.Name} não existe em {cmd.Table}.");
            case SqlKind.DropConstraint:
                if (!schema.Tables.ContainsKey(cmd.Table!)) return R(cmd, CmdState.Exists, $"A tabela {cmd.Table} não existe: nada a remover.");
                var stillThere = cmd.Name == "PRIMARY"
                    ? schema.PrimaryKeys.ContainsKey(cmd.Table!)
                    : schema.Constraints.TryGetValue(cmd.Table!, out var cs) && cs.ContainsKey(cmd.Name!);
                return stillThere
                    ? R(cmd, CmdState.Missing, $"A constraint {cmd.Name} ainda existe em {cmd.Table}.")
                    : R(cmd, CmdState.Exists, $"A constraint {cmd.Name} já não existe em {cmd.Table}.");
            case SqlKind.CreateRoutine:
                return CheckRoutine(cmd, schema);
            case SqlKind.DropRoutine:
                return schema.Objects.ContainsKey(Key(cmd))
                    ? R(cmd, CmdState.Missing, $"{cmd.ObjectType} {cmd.Name} ainda existe.")
                    : R(cmd, CmdState.Exists, $"{cmd.ObjectType} {cmd.Name} já não existe.");
            default:
                return R(cmd, CmdState.Unverifiable, "Comando que não dá para conferir só pela estrutura do banco (dados, permissões etc.).");
        }
    }

    private static string Key(SqlCommand c) => $"{c.ObjectType!.ToLowerInvariant()}:{c.Name}";

    private static bool HasIndex(DbSchema schema, string table, string index) =>
        schema.Indexes.TryGetValue(table, out var set) && set.Contains(index);

    /// <summary>
    /// Tabela que nao existe = falta. Tabela que existe: confere cada coluna do CREATE; se alguma falta ou tem outro tipo,
    /// e Diverge (rodar o CREATE daria erro, e o app nao inventa um ALTER): o detalhe lista as colunas.
    /// </summary>
    private static CheckedCommand CheckCreateTable(SqlCommand cmd, DbSchema schema)
    {
        if (!schema.Tables.TryGetValue(cmd.Table!, out var cols))
            return R(cmd, CmdState.Missing, $"A tabela {cmd.Table} não existe.");
        if (cmd.Columns.Count == 0)
            return R(cmd, CmdState.Exists, $"A tabela {cmd.Table} já existe (o script não permite ler as colunas para comparar).");
        var missing = new List<string>();
        var different = new List<string>();
        var fix = new List<SqlCommand>();
        foreach (var (name, type, def) in cmd.Columns)
        {
            if (!cols.TryGetValue(name, out var actual)) { missing.Add(name); fix.Add(new SqlCommand($"ALTER TABLE {cmd.Table} ADD COLUMN {def};")); }
            else if (!TypeMatches(type, actual)) { different.Add($"{name} (banco: {actual}; script: {type})"); fix.Add(new SqlCommand($"ALTER TABLE {cmd.Table} MODIFY COLUMN {def};")); }
        }
        if (missing.Count == 0 && different.Count == 0)
            return R(cmd, CmdState.Exists, $"A tabela {cmd.Table} já existe com as {cmd.Columns.Count} coluna(s) do script.");
        var parts = new List<string>();
        if (missing.Count > 0) parts.Add("faltam as colunas " + string.Join(", ", missing));
        if (different.Count > 0) parts.Add("tipo diferente em " + string.Join(", ", different));
        return R(cmd, CmdState.Diverges, $"A tabela {cmd.Table} já existe, mas " + string.Join("; ", parts) + ".") with { Suggestions = fix };
    }

    private static string Rule(string? r)
    {
        var x = Regex.Replace((r ?? "").Trim().ToUpperInvariant(), @"\s+", " ");
        return x is "" or "RESTRICT" ? "NO ACTION" : x;   // sem regra, RESTRICT e NO ACTION sao a mesma coisa no MySQL
    }

    private static bool SameList(IEnumerable<string> a, IEnumerable<string> b) => a.SequenceEqual(b, StringComparer.OrdinalIgnoreCase);

    private static string Cols(IEnumerable<string> c) => "(" + string.Join(", ", c) + ")";

    /// <summary>
    /// Chave estrangeira: com nome, procura pelo nome; sem nome (o banco da um nome automatico), pelas colunas e pela tabela de destino.
    /// Achou: confere colunas, tabela e colunas de destino e as regras ON UPDATE / ON DELETE; qualquer diferenca e Diverge.
    /// </summary>
    private static CheckedCommand CheckForeignKey(SqlCommand cmd, DbSchema schema)
    {
        var fk = cmd.ForeignKey!;
        if (!schema.Tables.ContainsKey(cmd.Table!)) return R(cmd, CmdState.Missing, $"A tabela {cmd.Table} não existe no banco.");
        schema.ForeignKeys.TryGetValue(cmd.Table!, out var list);
        list ??= new List<ForeignKeyInfo>();
        var found = cmd.Name is not null
            ? list.FirstOrDefault(f => Eq(f.Name, cmd.Name))
            : list.FirstOrDefault(f => SameList(f.Columns, fk.Columns) && Eq(f.RefTable, fk.RefTable) && SameList(f.RefColumns, fk.RefColumns));
        var label = cmd.Name ?? Cols(fk.Columns);
        if (found is null)
        {
            var why = schema.Tables.ContainsKey(fk.RefTable) ? "" : $" (a tabela de destino {fk.RefTable} também não existe)";
            return R(cmd, CmdState.Missing, $"A chave estrangeira {label} não existe em {cmd.Table}{why}.");
        }
        var diffs = new List<string>();
        if (!SameList(found.Columns, fk.Columns))
            diffs.Add($"colunas {Cols(found.Columns)} no banco e {Cols(fk.Columns)} no script");
        if (!Eq(found.RefTable, fk.RefTable) || !SameList(found.RefColumns, fk.RefColumns))
            diffs.Add($"referencia {found.RefTable}{Cols(found.RefColumns)} no banco e {fk.RefTable}{Cols(fk.RefColumns)} no script");
        if (Rule(found.DeleteRule) != Rule(fk.OnDelete))
            diffs.Add($"ON DELETE {Rule(found.DeleteRule)} no banco e {Rule(fk.OnDelete)} no script");
        if (Rule(found.UpdateRule) != Rule(fk.OnUpdate))
            diffs.Add($"ON UPDATE {Rule(found.UpdateRule)} no banco e {Rule(fk.OnUpdate)} no script");
        if (diffs.Count == 0)
            return R(cmd, CmdState.Exists, $"A chave estrangeira {found.Name} já existe igual em {cmd.Table}: {Cols(found.Columns)} → {found.RefTable}{Cols(found.RefColumns)}, ON DELETE {Rule(found.DeleteRule)}, ON UPDATE {Rule(found.UpdateRule)}.");
        return R(cmd, CmdState.Diverges, $"A chave estrangeira {found.Name} existe em {cmd.Table}, mas com diferenças: " + string.Join("; ", diffs) + ".")
            with { Suggestions = new[] { new SqlCommand($"ALTER TABLE {cmd.Table} DROP FOREIGN KEY {found.Name};"), cmd } };
    }

    private static CheckedCommand CheckPrimaryKey(SqlCommand cmd, DbSchema schema)
    {
        if (!schema.Tables.ContainsKey(cmd.Table!)) return R(cmd, CmdState.Missing, $"A tabela {cmd.Table} não existe no banco.");
        if (!schema.PrimaryKeys.TryGetValue(cmd.Table!, out var pk))
            return R(cmd, CmdState.Missing, $"A tabela {cmd.Table} não tem chave primária.");
        return SameList(pk, cmd.KeyColumns)
            ? R(cmd, CmdState.Exists, $"A chave primária {Cols(pk)} já existe em {cmd.Table}.")
            : R(cmd, CmdState.Diverges, $"{cmd.Table} já tem chave primária {Cols(pk)}, mas o script pede {Cols(cmd.KeyColumns)}.")
                with { Suggestions = new[] { new SqlCommand($"ALTER TABLE {cmd.Table} DROP PRIMARY KEY;"), cmd } };
    }

    private static CheckedCommand CheckModify(SqlCommand cmd, string column, DbSchema schema)
    {
        if (!schema.Tables.TryGetValue(cmd.Table!, out var cols)) return R(cmd, CmdState.Missing, $"A tabela {cmd.Table} não existe no banco.");
        if (!cols.TryGetValue(column, out var actual)) return R(cmd, CmdState.Missing, $"A coluna {cmd.Table}.{column} não existe.");
        return TypeMatches(cmd.Type!, actual)
            ? R(cmd, CmdState.Exists, $"{cmd.Table}.{column} já está como {actual}.")
            : R(cmd, CmdState.Missing, $"{cmd.Table}.{column} está como {actual}; o script muda para {cmd.Type}.");
    }

    private static CheckedCommand CheckRoutine(SqlCommand cmd, DbSchema schema)
    {
        if (!schema.Objects.TryGetValue(Key(cmd), out var body))
            return R(cmd, CmdState.Missing, $"{cmd.ObjectType} {cmd.Name} não existe.");
        if (cmd.ObjectType == "VIEW")
            return R(cmd, CmdState.Exists, $"A view {cmd.Name} já existe (o conteúdo não é comparado).");
        if (string.IsNullOrWhiteSpace(body))
            return R(cmd, CmdState.Exists, $"{cmd.ObjectType} {cmd.Name} já existe (o banco não informou o corpo para comparar).");
        return Norm(cmd.Text).Contains(Norm(body), StringComparison.Ordinal)
            ? R(cmd, CmdState.Exists, $"{cmd.ObjectType} {cmd.Name} já existe com o mesmo corpo.")
            : R(cmd, CmdState.Diverges, $"{cmd.ObjectType} {cmd.Name} existe, mas com o corpo diferente do script.")
                with { Suggestions = new[] { new SqlCommand($"DROP {cmd.ObjectType} IF EXISTS {cmd.Name};"), cmd } };
    }

    private static string Norm(string s) => Regex.Replace(s.ToLowerInvariant(), @"\s+", " ").Trim();

    private static readonly HashSet<string> IntTypes = new(StringComparer.OrdinalIgnoreCase) { "tinyint", "smallint", "mediumint", "int", "bigint" };

    private static (string Base, string? Args, bool Unsigned) Split(string type)
    {
        var t = Regex.Replace(type.Trim().ToLowerInvariant(), @"\s+", " ");
        var unsigned = t.Contains(" unsigned");
        t = t.Replace(" unsigned", "").Replace(" zerofill", "");
        var m = Regex.Match(t, @"^(\w+)\s*(\((.*)\))?");
        var b = m.Groups[1].Value;
        string? args = m.Groups[3].Success ? Regex.Replace(m.Groups[3].Value, @"\s+", "") : null;
        switch (b)
        {
            case "integer": b = "int"; break;
            case "dec": case "numeric": case "fixed": b = "decimal"; break;
            case "bool": case "boolean": b = "tinyint"; args = "1"; break;
            case "real": b = "double"; break;
        }
        return (b, args, unsigned);
    }

    /// <summary>
    /// Mesmo tipo, mesmo tamanho/escala e mesmo sinal. Tipo escrito sem tamanho (int, varchar) so confere o tipo;
    /// nos inteiros a largura de exibicao (int(11)) e ignorada, pois o MySQL 8 nem a guarda mais.
    /// </summary>
    public static bool TypeMatches(string expected, string actual)
    {
        var e = Split(expected);
        var a = Split(actual);
        if (e.Base != a.Base || e.Unsigned != a.Unsigned) return false;
        if (IntTypes.Contains(e.Base)) return true;
        return e.Args is null || string.Equals(e.Args, a.Args, StringComparison.Ordinal);
    }

    /// <summary>
    /// Marca os comandos que faltam (ou nao dao para conferir) e que ja entram no .sql por um script anterior da lista:
    /// o mesmo comando em dois scripts rodaria duas vezes e falharia na segunda.
    /// </summary>
    public static void MarkRepeated(IEnumerable<ScriptRow> rowsInOrder)
    {
        var first = new Dictionary<string, ScriptRow>(StringComparer.Ordinal);
        var created = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // tabelas que um CREATE TABLE da lista ainda vai criar
        foreach (var r in rowsInOrder)
        {
            if (r.Duplicate || r.Check is null) continue;
            foreach (var c in r.Check.Commands)
            {
                c.RepeatedOf = null;
                c.CreatedEarlier = false;
                if (r.RunMark is not null) continue;   // marcado como rodado: nao leva nem "toma" o lugar de outro
                if (c.State is not (CmdState.Missing or CmdState.Unverifiable)) continue;
                if (c.NoTableInDb && c.Cmd.Table is { } depTable && created.Contains(depTable)) c.CreatedEarlier = true;
                var key = Norm(SqlScriptParser.StripComments(c.Cmd.Text)).TrimEnd(';').Trim() + "|" + c.Cmd.Delimiter;
                if (first.TryGetValue(key, out var owner) && !ReferenceEquals(owner, r)) c.RepeatedOf = owner.Name;
                else first.TryAdd(key, r);
                if (c.State == CmdState.Missing && c.Cmd.Kind == SqlKind.CreateTable && c.Cmd.Table is { } made) created.Add(made);
            }
        }
    }

    /// <summary>Texto, por comando, para o painel de detalhes da tela.</summary>
    public static string Describe(ScriptCheck check)
    {
        var sb = new StringBuilder();
        foreach (var c in check.Commands)
        {
            sb.Append($"[{c.StateText}] {c.Cmd.Preview}\r\n        {c.Detail}\r\n");
            if (c.State != CmdState.Exists && c.Expected.Length > 0)
                sb.Append($"        Pede: {c.Expected}   |   Tem: {(c.Actual.Length > 0 ? c.Actual : "(não existe)")}\r\n");
            if (c.DivergenceKind.Length > 0) sb.Append($"        Divergência: {c.DivergenceKind}\r\n");
            if (c.Danger is not null && c.State != CmdState.Exists) sb.Append($"        ATENÇÃO: {c.Danger}\r\n");
            if (c.RepeatedOf is not null) sb.Append($"        Já entra pelo script {c.RepeatedOf}; não é repetido no .sql único.\r\n");
            foreach (var sg in c.Suggestions) sb.Append($"        Sugestão (revise): {sg.Preview}\r\n");
        }
        return sb.ToString();
    }
}
