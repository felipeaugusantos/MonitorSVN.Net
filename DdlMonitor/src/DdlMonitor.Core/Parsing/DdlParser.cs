using System.Text.RegularExpressions;

namespace DdlMonitor.Parsing;

/// <summary>Le um script DDL e lista os objetos que ele cria/altera. Um comando nao entendido vira Unverifiable.</summary>
public static class DdlParser
{
    private const string Id = @"(?:`[^`]+`|[A-Za-z_0-9$]+)";
    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant;

    private static string Q(string group) => $@"(?:{Id}\s*\.\s*)?(?<{group}>{Id})";

    private static readonly Regex CreateTable = new($@"^CREATE\s+(?:TEMPORARY\s+)?TABLE\s+(?:IF\s+NOT\s+EXISTS\s+)?{Q("t")}", Opt);
    private static readonly Regex CreateIndex = new($@"^CREATE\s+(?:(?<u>UNIQUE|FULLTEXT|SPATIAL)\s+)?INDEX\s+(?<n>{Id})\s+(?:USING\s+\w+\s+)?ON\s+{Q("t")}\s*(?=\()", Opt);
    private static readonly Regex AlterTable = new($@"^ALTER\s+(?:IGNORE\s+)?TABLE\s+{Q("t")}\s+(?<rest>.+)$", Opt);
    private static readonly Regex AddList = new(@"^ADD\s+(?:COLUMN\s+)?(?=\()", Opt);
    private static readonly Regex AddOne = new(@"^ADD\s+(?<body>.+)$", Opt);
    private static readonly Regex Modify = new($@"^MODIFY\s+(?:COLUMN\s+)?(?<c>{Id})\s+(?<rest>.+)$", Opt);
    private static readonly Regex Change = new($@"^CHANGE\s+(?:COLUMN\s+)?(?<o>{Id})\s+(?<n>{Id})\s+(?<rest>.+)$", Opt);
    private static readonly Regex IndexItem = new($@"^(?:(?<u>UNIQUE|FULLTEXT|SPATIAL)\s+)?(?:INDEX|KEY)\b\s*(?<n>{Id})?\s*(?:USING\s+\w+\s*)?(?=\()", Opt);
    private static readonly Regex UniqueItem = new($@"^(?<u>UNIQUE|FULLTEXT|SPATIAL)\s+(?<n>{Id})?\s*(?=\()", Opt);
    private static readonly Regex NonColumn = new(@"^(?:PRIMARY\s+KEY|FOREIGN\s+KEY|CONSTRAINT|CHECK|PARTITION|UNIQUE|FULLTEXT|SPATIAL)\b", Opt);
    private static readonly Regex ColumnItem = new($@"^(?:COLUMN\s+)?(?<c>{Id})\s+(?<rest>.+)$", Opt);
    private static readonly Regex TypeRx = new(@"^(?<t>[A-Za-z]+)(?:\s*(?<a>\([^)]*\)))?(?<u>\s+UNSIGNED)?", Opt);

    public static IReadOnlyList<DdlObject> Parse(string script)
    {
        var all = new List<DdlObject>();
        foreach (var cmd in SqlSplitter.Split(script))
        {
            try { all.AddRange(ParseCommand(cmd).Select(o => o with { Command = cmd })); }
            catch (Exception ex)
            {
                all.Add(Unverifiable(cmd, "", $"erro ao interpretar: {ex.Message}"));
            }
        }
        return all;
    }

    private static IEnumerable<DdlObject> ParseCommand(string cmd)
    {
        var m = CreateTable.Match(cmd);
        if (m.Success)
        {
            var t = Name(m.Groups["t"].Value);
            return [new DdlObject(ObjectKind.Table, t, t, cmd)];
        }

        m = CreateIndex.Match(cmd);
        if (m.Success)
        {
            var cols = SqlSplitter.BalancedContent(cmd, m.Index + m.Length);
            var t = Name(m.Groups["t"].Value);
            if (cols is null) return [Unverifiable(cmd, t, "indice sem lista de colunas")];
            return [new DdlObject(ObjectKind.Index, t, Name(m.Groups["n"].Value), cmd, Columns: IndexColumns(cols), Unique: m.Groups["u"].Success && m.Groups["u"].Value.Equals("UNIQUE", StringComparison.OrdinalIgnoreCase))];
        }

        m = AlterTable.Match(cmd);
        if (m.Success)
        {
            var t = Name(m.Groups["t"].Value);
            var list = new List<DdlObject>();
            foreach (var clause in SqlSplitter.SplitTopLevel(m.Groups["rest"].Value, ','))
                list.AddRange(ParseClause(t, clause));
            return list;
        }

        return [Unverifiable(cmd, "", "comando nao e CREATE TABLE/INDEX nem ALTER TABLE")];
    }

    private static IEnumerable<DdlObject> ParseClause(string table, string clause)
    {
        var m = AddList.Match(clause);
        if (m.Success)
        {
            var body = SqlSplitter.BalancedContent(clause, m.Length);
            if (body is null) return [Unverifiable(clause, table, "lista ADD ( ... ) sem fechamento")];
            return SqlSplitter.SplitTopLevel(body, ',').SelectMany(i => ParseAddItem(table, i)).ToList();
        }

        m = AddOne.Match(clause);
        if (m.Success) return ParseAddItem(table, m.Groups["body"].Value);

        m = Modify.Match(clause);
        if (m.Success)
        {
            var type = NormalizeType(m.Groups["rest"].Value);
            if (type is null) return [Unverifiable(clause, table, "tipo nao reconhecido")];
            return [new DdlObject(ObjectKind.ModifyColumn, table, Name(m.Groups["c"].Value), clause, Type: type)];
        }

        m = Change.Match(clause);
        if (m.Success)
        {
            var type = NormalizeType(m.Groups["rest"].Value);
            if (type is null) return [Unverifiable(clause, table, "tipo nao reconhecido")];
            return [new DdlObject(ObjectKind.ModifyColumn, table, Name(m.Groups["n"].Value), clause, OldName: Name(m.Groups["o"].Value), Type: type)];
        }

        return [Unverifiable(clause, table, "alteracao nao tratada (DROP/RENAME/ENGINE/...)")];
    }

    private static IEnumerable<DdlObject> ParseAddItem(string table, string item)
    {
        item = item.Trim();
        var m = IndexItem.Match(item);
        if (!m.Success) m = UniqueItem.Match(item);
        if (m.Success)
        {
            var name = m.Groups["n"];
            var cols = SqlSplitter.BalancedContent(item, m.Index + m.Length);
            if (!name.Success || cols is null)
                return [Unverifiable(item, table, "indice sem nome ou sem colunas")];
            return [new DdlObject(ObjectKind.Index, table, Name(name.Value), item, Columns: IndexColumns(cols), Unique: m.Groups["u"].Success && m.Groups["u"].Value.Equals("UNIQUE", StringComparison.OrdinalIgnoreCase))];
        }

        if (NonColumn.IsMatch(item))
            return [Unverifiable(item, table, "chave/constraint nao verificada")];

        m = ColumnItem.Match(item);
        if (m.Success)
        {
            var type = NormalizeType(m.Groups["rest"].Value);
            if (type is not null)
                return [new DdlObject(ObjectKind.Column, table, Name(m.Groups["c"].Value), item, Type: type)];
        }
        return [Unverifiable(item, table, "item do ADD nao reconhecido")];
    }

    private static DdlObject Unverifiable(string source, string table, string reason)
    {
        var s = Regex.Replace(source, @"\s+", " ").Trim();
        return new DdlObject(ObjectKind.Unverifiable, table, "", s, Reason: reason);
    }

    public static string Name(string raw) => raw.Trim().Trim('`').ToUpperInvariant();

    private static IReadOnlyList<string> IndexColumns(string list) =>
        SqlSplitter.SplitTopLevel(list, ',')
            .Select(c => Regex.Replace(c, @"\(.*\)|\s+(ASC|DESC)\s*$", "", RegexOptions.IgnoreCase | RegexOptions.Singleline).Trim())
            .Select(Name)
            .ToList();

    /// <summary>"DECIMAL (12,4) DEFAULT NULL" -> "decimal(12,4)"; "int unsigned" -> "int unsigned".</summary>
    public static string? NormalizeType(string text)
    {
        var m = TypeRx.Match(text.Trim());
        if (!m.Success) return null;
        var t = m.Groups["t"].Value.ToLowerInvariant();
        var a = m.Groups["a"].Success ? Regex.Replace(m.Groups["a"].Value, @"\s+", "") : "";
        var u = m.Groups["u"].Success ? " unsigned" : "";
        return t + a + u;
    }
}
