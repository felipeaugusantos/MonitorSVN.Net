using System.Text.RegularExpressions;
using DdlMonitor.Configuration;

namespace DdlMonitor.Database;

/// <summary>Pasta do SVN -> banco modelo, pelo prefixo da versao (a build final da pasta muda e nao conta).</summary>
public sealed class VersionDatabaseMapper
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
