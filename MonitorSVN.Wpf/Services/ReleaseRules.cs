namespace MonitorSVN.Services;

public enum ReleaseVerdict { Unknown, Latest, NotLatest }

/// <summary>
/// Regra "a ultima release de cada versao vai para a pasta VERSOES; as demais para _VERSOES_INDIVIDUAIS".
/// Nome da versao: 379.48.2.30.74.150.100.21 = base + cliente (74.150.100) + numero do build (.21). A "versao" e tudo menos o
/// ultimo numero; a ultima release e o maior build entre os jobs do Jenkins com a mesma versao.
/// </summary>
public static class ReleaseRules
{
    private const int MinParts = 7;   // abaixo disso (ex.: copias especificas, 5 partes) o nome nao tem build: regra nao se aplica

    private static string BaseName(string name)
    {
        name = name.Trim();
        foreach (var suffix in new[] { "_CLOUD", "_LOCAL" })
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) name = name[..^suffix.Length];
        return name;
    }

    /// <summary>(versao sem o build, numero do build) ou null se o nome nao tem o formato esperado.</summary>
    public static (string Group, int Build)? Parse(string name)
    {
        var parts = BaseName(name).Split('.');
        if (parts.Length < MinParts || parts.Any(p => p.Length == 0 || p.Any(c => c is < '0' or > '9'))) return null;
        return int.TryParse(parts[^1], out var build) ? (string.Join('.', parts[..^1]), build) : null;
    }

    /// <summary>Releases (nomes de job) da mesma versao, da mais nova para a mais antiga.</summary>
    public static List<string> Releases(string name, IEnumerable<string> jobNames)
    {
        var self = Parse(name);
        if (self is null) return new();
        return jobNames
            .Select(j => (Name: j, P: Parse(j)))
            .Where(x => x.P is { } p && string.Equals(p.Group, self.Value.Group, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.P!.Value.Build)
            .Select(x => x.Name).ToList();
    }

    /// <summary>Latest se nenhum job da mesma versao tem build maior; Unknown se o nome nao tem build.</summary>
    public static (ReleaseVerdict Verdict, string? Latest) Evaluate(string name, IEnumerable<string> jobNames)
    {
        var self = Parse(name);
        if (self is null) return (ReleaseVerdict.Unknown, null);
        var releases = Releases(name, jobNames);
        var top = releases.FirstOrDefault();
        var topBuild = top is null ? self.Value.Build : Parse(top)!.Value.Build;
        return topBuild > self.Value.Build ? (ReleaseVerdict.NotLatest, top) : (ReleaseVerdict.Latest, top ?? name);
    }
}
