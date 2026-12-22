using System.Text;
using System.Text.RegularExpressions;

namespace MonitorSVN.Services;

/// <summary>Estrutura de um banco: colunas (tabela -> coluna -> COLUMN_TYPE, como "decimal(12,2)"), indices e rotinas.</summary>
public sealed class DbSchema
{
    public Dictionary<string, Dictionary<string, string>> Tables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, HashSet<string>> Indexes { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>"procedure:nome", "function:nome", "trigger:nome" ou "view:nome" -> corpo (null quando o banco nao informa).</summary>
    public Dictionary<string, string?> Objects { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void Add(string table, string column, string type)
    {
        if (!Tables.TryGetValue(table, out var cols)) Tables[table] = cols = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        cols[column] = type;
    }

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

    /// <summary>Comandos que consertariam o que diverge (ALTER ... MODIFY/ADD, DROP + CREATE). Nunca entram sozinhos no .sql: so se o usuario pedir.</summary>
    public IReadOnlyList<SqlCommand> Suggestions { get; init; } = Array.Empty<SqlCommand>();

    public string StateText => RepeatedOf is not null ? "Repetido" : State switch
    {
        CmdState.Exists => "Já existe",
        CmdState.Missing => "Falta",
        CmdState.Diverges => "Diverge",
        _ => "Não verificável"
    };

    /// <summary>Entra no .sql: falta, e nao e repeticao de comando de outro script.</summary>
    public bool PendingMissing => State == CmdState.Missing && RepeatedOf is null;
    public bool PendingUnverifiable => State == CmdState.Unverifiable && RepeatedOf is null;
}

/// <summary>Resultado da conferencia de um script com o banco.</summary>
public sealed class ScriptCheck
{
    public List<CheckedCommand> Commands { get; init; } = new();

    public int Count(CmdState s) => Commands.Count(c => c.State == s);
    public int Repeated => Commands.Count(c => c.RepeatedOf is not null);
    public bool HasSuggestions => Commands.Any(c => c.Suggestions.Count > 0);

    public string StatusText =>
        Commands.Count == 0 ? "Vazio"
        : Commands.Any(c => c.PendingMissing) ? "Rodar"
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
            Add(CmdState.Missing, "faltam");
            Add(CmdState.Diverges, "divergem");
            Add(CmdState.Unverifiable, "não verificáveis");
            if (Repeated > 0) parts.Add($"{Repeated} repetidos em outro script");
            return $"{Commands.Count} comando(s): " + string.Join(", ", parts);
        }
    }
}

/// <summary>Confere os comandos de um script com a estrutura do banco modelo (so leitura).</summary>
public static class ScriptChecker
{
    public static ScriptCheck Check(string scriptText, DbSchema schema)
    {
        var check = new ScriptCheck();
        var cmds = SqlScriptParser.Parse(scriptText);
        for (var i = 0; i < cmds.Count; i++)
        {
            var c = CheckCommand(cmds[i], schema);
            // DROP seguido do CREATE do mesmo objeto (padrao de "recriar"): o DROP sozinho apagaria o que o CREATE excluido manteria
            if (cmds[i].Kind is SqlKind.DropTable or SqlKind.DropRoutine && i + 1 < cmds.Count && SameObject(cmds[i], cmds[i + 1]))
            {
                var create = CheckCommand(cmds[i + 1], schema);
                c = new CheckedCommand(cmds[i], create.State, "Segue o CREATE logo abaixo: " + create.Detail);
            }
            check.Commands.Add(c);
        }
        return check;
    }

    private static bool SameObject(SqlCommand drop, SqlCommand next) =>
        drop.Kind == SqlKind.DropTable ? next.Kind == SqlKind.CreateTable && string.Equals(drop.Table, next.Table, StringComparison.OrdinalIgnoreCase)
        : next.Kind == SqlKind.CreateRoutine && drop.ObjectType == next.ObjectType && string.Equals(drop.Name, next.Name, StringComparison.OrdinalIgnoreCase);

    private static CheckedCommand R(SqlCommand c, CmdState s, string d) => new(c, s, d);

    public static CheckedCommand CheckCommand(SqlCommand cmd, DbSchema schema)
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
                return HasIndex(schema, cmd.Table!, cmd.Name!)
                    ? R(cmd, CmdState.Exists, $"O índice {cmd.Name} já existe em {cmd.Table}.")
                    : R(cmd, CmdState.Missing, $"O índice {cmd.Name} não existe em {cmd.Table}.");
            case SqlKind.DropIndex:
                return schema.Tables.ContainsKey(cmd.Table!) && HasIndex(schema, cmd.Table!, cmd.Name!)
                    ? R(cmd, CmdState.Missing, $"O índice {cmd.Name} ainda existe em {cmd.Table}.")
                    : R(cmd, CmdState.Exists, $"O índice {cmd.Name} já não existe em {cmd.Table}.");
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
        foreach (var r in rowsInOrder)
        {
            if (r.Duplicate || r.Check is null) continue;
            foreach (var c in r.Check.Commands)
            {
                c.RepeatedOf = null;
                if (r.RunMark is not null) continue;   // marcado como rodado: nao leva nem "toma" o lugar de outro
                if (c.State is not (CmdState.Missing or CmdState.Unverifiable)) continue;
                var key = Norm(SqlScriptParser.StripComments(c.Cmd.Text)).TrimEnd(';').Trim() + "|" + c.Cmd.Delimiter;
                if (first.TryGetValue(key, out var owner) && !ReferenceEquals(owner, r)) c.RepeatedOf = owner.Name;
                else first.TryAdd(key, r);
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
            if (c.RepeatedOf is not null) sb.Append($"        Já entra pelo script {c.RepeatedOf}; não é repetido no .sql único.\r\n");
            foreach (var sg in c.Suggestions) sb.Append($"        Sugestão (revise): {sg.Preview}\r\n");
        }
        return sb.ToString();
    }
}
