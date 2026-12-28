using MonitorSVN.Models;

namespace MonitorSVN.Services;

/// <summary>Uma versao (sem o numero do build) no periodo do Resumo e para onde vao as suas releases.</summary>
public sealed record ReleaseRow(string Group, string Latest, int Generated, string Where, bool HasLatest = true)
{
    public string Releases => Generated.ToString();
    public string StateText => HasLatest ? "Última gerada" : "Só anteriores";
}

public sealed class ReleaseSummary
{
    public int Versions { get; init; }          // versoes (releases) geradas no periodo, sem repetir
    public int LatestCount { get; init; }       // dessas, quantas sao a ultima release da sua versao
    public int OlderCount { get; init; }        // dessas, quantas sao anteriores
    public int Unknown { get; init; }           // sem build no nome (nao entram na regra)
    public bool FromJenkins { get; init; }      // false: ultima release estimada so pelo que foi gerado no periodo
    public IReadOnlyList<ReleaseRow> Rows { get; init; } = Array.Empty<ReleaseRow>();

    /// <summary>
    /// Versoes geradas no periodo agrupadas por versao. <paramref name="jobNames"/> = jobs do Jenkins (null se nao deu para consultar:
    /// a ultima release vira a maior gerada no periodo e o resumo avisa).
    /// </summary>
    public static ReleaseSummary Calculate(IEnumerable<LogEntry> entriesInPeriod, IReadOnlyList<string>? jobNames)
    {
        var names = entriesInPeriod.Where(e => e.Status == BuildStatus.Generated && !string.IsNullOrWhiteSpace(e.Version))
            .Select(e => e.Version.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var parsed = names.Select(n => (Name: n, P: ReleaseRules.Parse(n))).ToList();
        var known = parsed.Where(x => x.P is not null).ToList();
        var jobs = jobNames ?? known.Select(x => x.Name).ToList();   // sem Jenkins: so o que foi gerado

        int latest = 0, older = 0;
        var rows = new List<ReleaseRow>();
        foreach (var g in known.GroupBy(x => x.P!.Value.Group, StringComparer.OrdinalIgnoreCase))
        {
            var members = g.OrderByDescending(x => x.P!.Value.Build).Select(x => x.Name).ToList();
            var top = ReleaseRules.Releases(members[0], jobs).FirstOrDefault() ?? members[0];
            var topBuild = ReleaseRules.Parse(top)!.Value.Build;
            if (topBuild < ReleaseRules.Parse(members[0])!.Value.Build) top = members[0];   // gerada e ainda fora da lista de jobs

            var hasLatest = members.Any(m => ReleaseRules.Parse(m)!.Value.Build >= ReleaseRules.Parse(top)!.Value.Build);
            var olderNames = members.Where(m => ReleaseRules.Parse(m)!.Value.Build < ReleaseRules.Parse(top)!.Value.Build).ToList();
            latest += hasLatest ? 1 : 0;
            older += olderNames.Count;

            string Tail(string n) => "." + ReleaseRules.Parse(n)!.Value.Build;
            var where = hasLatest
                ? "Última → VERSOES" + (olderNames.Count > 0 ? $"; {string.Join(", ", olderNames.Select(Tail))} → _VERSOES_INDIVIDUAIS" : "")
                : $"{string.Join(", ", olderNames.Select(Tail))} → _VERSOES_INDIVIDUAIS (a última, {Tail(top)}, não foi gerada no período)";
            rows.Add(new ReleaseRow(g.Key, top, members.Count, where, hasLatest));
        }

        return new ReleaseSummary
        {
            Versions = names.Count - (parsed.Count - known.Count),
            LatestCount = latest,
            OlderCount = older,
            Unknown = parsed.Count - known.Count,
            FromJenkins = jobNames is not null,
            Rows = rows.OrderBy(r => r.Group, StringComparer.OrdinalIgnoreCase).ToList()
        };
    }
}
