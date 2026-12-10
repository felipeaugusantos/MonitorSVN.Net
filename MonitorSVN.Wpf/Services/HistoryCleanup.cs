using MonitorSVN.Models;

namespace MonitorSVN.Services;

/// <summary>
/// Limpeza do historico herdado de versoes antigas do programa, que registravam como "versao" pastas
/// que nao sao versoes (ex.: src, padra_atualizado). So mexe em registros com ERRO: quem ja gerou
/// build (ou espera por um) nunca e escondido.
/// </summary>
public static class HistoryCleanup
{
    /// <summary>Marca como excluidos os registros com erro cuja versao nao tem formato de versao. Devolve os marcados.</summary>
    public static IReadOnlyList<LogEntry> DismissInvalidVersions(IEnumerable<LogEntry> entries,
        IEnumerable<string>? monitoredDirs = null)
    {
        // diretorios de projeto unico (ex.: Plugin-Reforma) usam o proprio nome como versao
        var projectNames = new HashSet<string>(
            (monitoredDirs ?? []).Select(d => d.TrimEnd('/').Split('/')[^1]), StringComparer.OrdinalIgnoreCase);
        var dismissed = new List<LogEntry>();
        foreach (var entry in entries)
        {
            if (entry.Dismissed || entry.Status != BuildStatus.Error) continue;
            if (SvnLogParser.IsVersionName(entry.Version ?? "")) continue;
            if (projectNames.Contains(entry.Version ?? "")) continue;
            entry.Dismissed = true;
            dismissed.Add(entry);
        }
        return dismissed;
    }
}
