using System.Text.RegularExpressions;
using DdlMonitor.Database;
using DdlMonitor.Parsing;

namespace DdlMonitor.Analysis;

public enum ObjectStatus { Applied, Pending, NotVerifiable }

public sealed record ObjectResult(DdlObject Object, ObjectStatus Status, string Detail)
{
    /// <summary>Nome legivel: TABELA, TABELA.COLUNA, TABELA.INDICE ou o trecho do comando.</summary>
    public string DisplayName => Object.Kind switch
    {
        ObjectKind.Table => Object.Name,
        ObjectKind.Unverifiable => Object.Source.Length > 80 ? Object.Source[..80] + "..." : Object.Source,
        _ => $"{Object.Table}.{Object.Name}",
    };

    /// <summary>Nome curto para a frase de aviso: tabela e indice sozinhos, coluna com a tabela.</summary>
    public string ShortName => Object.Kind is ObjectKind.Table or ObjectKind.Index ? Object.Name : DisplayName;

    public string TypeName => Object.Kind switch
    {
        ObjectKind.Table => "Tabela",
        ObjectKind.Column => "Coluna",
        ObjectKind.Index => "Indice",
        ObjectKind.ModifyColumn => "Alteracao de coluna",
        _ => "Outro comando",
    };
}

/// <summary>Compara os objetos do script com o schema do banco modelo. Nunca presume "aplicado" sem ver o objeto.</summary>
public static class ObjectClassifier
{
    public static List<ObjectResult> Classify(IEnumerable<DdlObject> objects, DbSchema schema) =>
        objects.Select(o => Classify(o, schema)).ToList();

    public static ObjectResult Classify(DdlObject o, DbSchema schema)
    {
        try { return ClassifyCore(o, schema); }
        catch (Exception ex) { return new ObjectResult(o, ObjectStatus.NotVerifiable, "erro ao conferir: " + ex.Message); }
    }

    private static ObjectResult ClassifyCore(DdlObject o, DbSchema schema)
    {
        if (o.Kind == ObjectKind.Unverifiable)
            return new(o, ObjectStatus.NotVerifiable, o.Reason ?? "comando nao verificavel");

        var table = schema.Find(o.Table);
        if (o.Kind == ObjectKind.Table)
            return table is not null ? new(o, ObjectStatus.Applied, "") : new(o, ObjectStatus.Pending, "tabela nao existe");
        if (table is null)
            return new(o, ObjectStatus.Pending, $"tabela {o.Table} nao existe");

        switch (o.Kind)
        {
            case ObjectKind.Column:
                return table.Columns.ContainsKey(o.Name)
                    ? new(o, ObjectStatus.Applied, "")
                    : new(o, ObjectStatus.Pending, "coluna nao existe");

            case ObjectKind.Index:
            {
                if (!table.Indexes.TryGetValue(o.Name, out var idx))
                    return new(o, ObjectStatus.Pending, "indice nao existe");
                var want = o.Columns ?? [];
                if (!idx.Columns.SequenceEqual(want, StringComparer.OrdinalIgnoreCase))
                    return new(o, ObjectStatus.Pending, $"indice existe com colunas diferentes ({string.Join(",", idx.Columns)})");
                if (o.Unique && !idx.Unique)
                    return new(o, ObjectStatus.Pending, "indice existe mas nao e UNIQUE");
                return new(o, ObjectStatus.Applied, "");
            }

            case ObjectKind.ModifyColumn:
            {
                if (!table.Columns.TryGetValue(o.Name, out var actual))
                    return o.OldName is not null && table.Columns.ContainsKey(o.OldName)
                        ? new(o, ObjectStatus.Pending, $"coluna ainda com o nome antigo {o.OldName}")
                        : new(o, ObjectStatus.Pending, "coluna nao existe");
                if (o.Type is null) return new(o, ObjectStatus.NotVerifiable, "tipo esperado desconhecido");
                return TypesMatch(o.Type, actual)
                    ? new(o, ObjectStatus.Applied, "")
                    : new(o, ObjectStatus.Pending, $"tipo atual {actual}, esperado {o.Type}");
            }
        }
        return new(o, ObjectStatus.NotVerifiable, "tipo de objeto desconhecido");
    }

    private static readonly HashSet<string> IntTypes = ["tinyint", "smallint", "mediumint", "int", "bigint"];
    private static readonly Regex TypeRx = new(@"^(?<t>[a-z]+)\s*(?<a>\(.*?\))?\s*(?<u>unsigned)?", RegexOptions.CultureInvariant);

    /// <summary>Compara tipo esperado (do script) com COLUMN_TYPE. Largura de inteiro (int(11)) e ignorada; sem argumentos no esperado, so o tipo base conta.</summary>
    public static bool TypesMatch(string expected, string actual)
    {
        var e = Split(expected);
        var a = Split(actual);
        if (e.Base != a.Base || e.Unsigned != a.Unsigned) return false;
        if (IntTypes.Contains(e.Base)) return true;
        return e.Args.Length == 0 || e.Args == a.Args;
    }

    private static (string Base, string Args, bool Unsigned) Split(string type)
    {
        var m = TypeRx.Match(type.Trim().ToLowerInvariant());
        if (!m.Success) return (type.Trim().ToLowerInvariant(), "", false);
        var b = m.Groups["t"].Value;
        var args = m.Groups["a"].Success ? Regex.Replace(m.Groups["a"].Value, @"\s+", "") : "";
        switch (b)
        {
            case "integer": b = "int"; break;
            case "numeric" or "dec" or "fixed": b = "decimal"; break;
            case "bool" or "boolean": b = "tinyint"; break;
        }
        return (b, args, m.Groups["u"].Success);
    }
}
