using MonitorSVN.Models;

namespace MonitorSVN.Services;

/// <summary>Filtro rapido (chips) da lista de monitoramentos.</summary>
public enum ListChip { All, Running, Pending, Errors, Ddl, Ready }

public static class ListFilter
{
    public static bool Matches(LogEntry e, ListChip chip) => chip switch
    {
        ListChip.Running => e.Status == BuildStatus.InProgress,
        ListChip.Pending => e.Status == BuildStatus.Pending,
        ListChip.Errors => e.Status == BuildStatus.Error && e.ResolvedBy is null,
        ListChip.Ddl => e.HasPendingDdl,
        ListChip.Ready => DestinationCheck.IsReady(e, false) || DestinationCheck.IsReady(e, true),
        _ => true,
    };

    public static int Count(IEnumerable<LogEntry> entries, ListChip chip) =>
        entries.Count(e => !e.Dismissed && Matches(e, chip));

    public static string Label(ListChip chip) => chip switch
    {
        ListChip.Running => "Em andamento",
        ListChip.Pending => "Pendentes",
        ListChip.Errors => "Erros",
        ListChip.Ddl => "DDL pendente",
        ListChip.Ready => "Prontos para copiar",
        _ => "Todos",
    };

    /// <summary>Texto da coluna Geração: "11:39 → 12:12, 33 min", "11:39 → em andamento" ou "—".</summary>
    public static string Generation(DateTime? started, DateTime? finished, BuildStatus status)
    {
        if (started is not { } s) return "—";
        if (finished is not { } f)
            return status == BuildStatus.InProgress ? $"{s:HH:mm} → em andamento" : $"{s:HH:mm} → —";
        var min = (int)Math.Round((f - s).TotalMinutes);
        return $"{s:HH:mm} → {f:HH:mm}, " + (min < 1 ? "<1 min" : $"{min} min");
    }
}
