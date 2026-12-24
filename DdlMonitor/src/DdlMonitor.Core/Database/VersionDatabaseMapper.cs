using System.Text.RegularExpressions;
using DdlMonitor.Configuration;

namespace DdlMonitor.Database;

/// <summary>Pasta do SVN -> banco modelo, pelo prefixo da versao (a build final da pasta muda e nao conta).</summary>
/// <summary>Descobre o banco modelo de uma pasta de versao.</summary>
public interface IDatabaseResolver
{
    string? ResolveDatabase(string folderUrlOrName);
}

public sealed class VersionDatabaseMapper : IDatabaseResolver
{
    private readonly List<(int[] Parts, VersionMapEntry Entry)> _entries;

    public VersionDatabaseMapper(IEnumerable<VersionMapEntry> map)
    {
        _entries = map
            .Select(m => (Parts: Parse(m.Prefix), Entry: m))
            .Where(x => x.Parts.Length > 0)
            .OrderByDescending(x => x.Parts.Length)
            .ToList();
    }

    /// <summary>Aceita a URL da pasta ou so o nome. Retorna null se nenhum prefixo casar.</summary>
    public VersionMapEntry? Resolve(string folderUrlOrName)
    {
        var v = Parse(LastSegment(folderUrlOrName));
        foreach (var (parts, entry) in _entries)
            if (parts.Length <= v.Length && parts.AsSpan().SequenceEqual(v.AsSpan(0, parts.Length)))
                return entry;
        return null;
    }

    public string? ResolveDatabase(string folderUrlOrName) => Resolve(folderUrlOrName)?.Database;

    public static string LastSegment(string urlOrName) =>
        urlOrName.Trim().TrimEnd('/', '\\').Split('/', '\\').Last();

    /// <summary>"379.48.02.30.72.461" -> [379,48,2,30,72,461]. Zero a esquerda nao conta (02 == 2).</summary>
    public static int[] Parse(string version)
    {
        var m = Regex.Match(version.Trim(), @"^\d+(?:\.\d+)*");
        if (!m.Success) return [];
        return m.Value.Split('.').Select(p => int.TryParse(p, out var n) ? n : -1).ToArray();
    }
}

/// <summary>
/// Mapa explicito primeiro; sem ele, pela convencao dos bancos modelo. Tenta o nome inteiro da pasta (pasta sem build:
/// 379.48.2.30.74.150.100 -> BANCO_AUTCOM_379_48_02_30_74_150_100) e, se esse banco nao existe, sem a ultima parte, que e a
/// build (379.48.2.30.74.150.100.21 -> BANCO_AUTCOM_379_48_02_30_74_150_100). So vale se o banco existe em <c>available</c>.
/// Pasta com sufixo (74.111_CLIENTE) nao segue a convencao e fica sem banco.
/// </summary>
public sealed class ConventionDatabaseResolver(IDatabaseResolver explicitMap, IReadOnlyCollection<string> available) : IDatabaseResolver
{
    private static readonly Regex Plain = new(@"^\d+(\.\d+){3,}$", RegexOptions.CultureInvariant);

    public string? ResolveDatabase(string folderUrlOrName) =>
        explicitMap.ResolveDatabase(folderUrlOrName) ?? Guess(folderUrlOrName, available);

    public static string? Guess(string folderUrlOrName, IEnumerable<string> available)
    {
        var name = VersionDatabaseMapper.LastSegment(folderUrlOrName);
        if (!Plain.IsMatch(name)) return null;
        var list = available as IReadOnlyCollection<string> ?? available.ToList();
        var all = name.Split('.').Select(int.Parse).ToList();
        foreach (var segs in new[] { all, all.SkipLast(1).ToList() })
        {
            if (segs.Count < 3) continue;
            var guess = "BANCO_AUTCOM_" + string.Join("_", segs.Select(n => n.ToString("00")));
            var hit = list.FirstOrDefault(a => a.Equals(guess, StringComparison.OrdinalIgnoreCase));
            if (hit is not null) return hit;
        }
        return null;
    }
}
