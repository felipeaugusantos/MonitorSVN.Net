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

    /// <summary>
    /// A linha aparece na lista? Com busca: so o que casa (e o cartao ativo). Com cartao ativo: o que casa com ele, mais os
    /// commits de um grupo que o usuario expandiu (senao a seta de expandir nao faria nada quando o cartao esconde o commit).
    /// Sem nenhum dos dois: grupos recolhidos e o dia escolhido. <paramref name="day"/> nulo = todos os dias (quem chama passa nulo
    /// quando o cartao esta ativo e o usuario ainda nao escolheu um dia).
    /// </summary>
    public static bool ShowRow(LogEntry e, ListChip chip, bool searching, bool searchMatches, bool groupVisible, DateTime? day)
    {
        var chipOk = chip == ListChip.All || Matches(e, chip);
        if (searching) return chipOk && searchMatches;
        var dayOk = day is not { } d || e.Timestamp.Date == d.Date;
        if (chip != ListChip.All) return (chipOk || (e.IsChild && groupVisible)) && dayOk;
        return groupVisible && dayOk;
    }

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
