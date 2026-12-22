using System.Text;
using System.Text.RegularExpressions;

namespace MonitorSVN.Services;

/// <summary>Colunas de um banco: tabela -> coluna -> tipo (COLUMN_TYPE do information_schema, como "decimal(12,2)").</summary>
public sealed class DbSchema
{
    public Dictionary<string, Dictionary<string, string>> Tables { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void Add(string table, string column, string type)
    {
        if (!Tables.TryGetValue(table, out var cols)) Tables[table] = cols = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        cols[column] = type;
    }
}

public enum CmdState { Exists, Missing, Diverges, Unverifiable }

public sealed record CheckedCommand(SqlCommand Cmd, CmdState State, string Detail)
{
    public string StateText => State switch
    {
        CmdState.Exists => "Já existe",
        CmdState.Missing => "Falta",
        CmdState.Diverges => "Diverge",
        _ => "Não verificável"
    };
}

/// <summary>Resultado da conferencia de um script com o banco.</summary>
public sealed class ScriptCheck
{
    public List<CheckedCommand> Commands { get; init; } = new();

    public int Count(CmdState s) => Commands.Count(c => c.State == s);

    public string StatusText =>
        Commands.Count == 0 ? "Vazio"
        : Count(CmdState.Missing) > 0 ? "Rodar"
        : Count(CmdState.Diverges) > 0 ? "Divergente"
        : Count(CmdState.Unverifiable) > 0 ? "Não verificável"
        : "Já aplicado";

    /// <summary>Entra no .sql unico: falta algo, ou tem comando que nao da para conferir.</summary>
    public bool NeedsRun => Count(CmdState.Missing) > 0 || Count(CmdState.Unverifiable) > 0;

    public string Summary
    {
        get
        {
            if (Commands.Count == 0) return "sem comandos";
            var parts = new List<string>();
            void Add(CmdState s, string text) { var n = Count(s); if (n > 0) parts.Add($"{n} {text}"); }
            Add(CmdState.Exists, "já existem");
            Add(CmdState.Missing, "faltam");
            Add(CmdState.Diverges, "divergem");
            Add(CmdState.Unverifiable, "não verificáveis");
            return $"{Commands.Count} comando(s): " + string.Join(", ", parts);
        }
    }
}

/// <summary>Confere os comandos ADD COLUMN de um script com a estrutura do banco modelo (so leitura).</summary>
public static class ScriptChecker
{
    public static ScriptCheck Check(string scriptText, DbSchema schema)
    {
        var check = new ScriptCheck();
        foreach (var cmd in SqlScriptParser.Parse(scriptText))
            check.Commands.Add(CheckCommand(cmd, schema));
        return check;
    }

    public static CheckedCommand CheckCommand(SqlCommand cmd, DbSchema schema)
    {
        if (!cmd.IsAddColumn)
            return new CheckedCommand(cmd, CmdState.Unverifiable, "Comando que não é ADD de coluna: não dá para conferir só pela estrutura.");
        if (!schema.Tables.TryGetValue(cmd.Table!, out var cols))
            return new CheckedCommand(cmd, CmdState.Missing, $"A tabela {cmd.Table} não existe no banco.");
        if (!cols.TryGetValue(cmd.Column!, out var actual))
            return new CheckedCommand(cmd, CmdState.Missing, $"A coluna {cmd.Table}.{cmd.Column} não existe.");
        return TypeMatches(cmd.Type!, actual)
            ? new CheckedCommand(cmd, CmdState.Exists, $"{cmd.Table}.{cmd.Column} já existe como {actual}.")
            : new CheckedCommand(cmd, CmdState.Diverges, $"{cmd.Table}.{cmd.Column} existe como {actual}, mas o script pede {cmd.Type}.");
    }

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

    /// <summary>Texto, por comando, para o painel de detalhes da tela.</summary>
    public static string Describe(ScriptCheck check)
    {
        var sb = new StringBuilder();
        foreach (var c in check.Commands)
            sb.Append($"[{c.StateText}] {c.Cmd.Preview}\r\n        {c.Detail}\r\n");
        return sb.ToString();
    }
}
