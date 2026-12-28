namespace MonitorSVN.Services;

/// <summary>Filtro rapido (cartoes) da Central de avisos.</summary>
public enum NoticeChip { All, Unread, Errors, Build, Ddl, Other }

public static class NoticeFilter
{
    public static bool Matches(NoticeItem n, NoticeChip chip) => chip switch
    {
        NoticeChip.Unread => !n.Read,
        NoticeChip.Errors => n.Severity == NoticeSeverity.Error,
        NoticeChip.Build => n.Kind == NoticeKind.Build,
        NoticeChip.Ddl => n.Kind == NoticeKind.Ddl,
        NoticeChip.Other => n.Kind is NoticeKind.Monitor or NoticeKind.Fechamento,
        _ => true,
    };

    public static string Label(NoticeChip chip) => chip switch
    {
        NoticeChip.Unread => "Não lidos",
        NoticeChip.Errors => "Erros",
        NoticeChip.Build => "Build",
        NoticeChip.Ddl => "DDL",
        NoticeChip.Other => "Monitor e fechamento",
        _ => "Todos",
    };

    /// <summary>Todos os termos (separados por espaco) precisam aparecer no titulo ou no texto; vazio casa tudo.</summary>
    public static bool MatchesSearch(NoticeItem n, string? query)
    {
        var terms = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var t in terms)
            if (!n.Title.Contains(t, StringComparison.OrdinalIgnoreCase) && !n.Text.Contains(t, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    public static string DayLabel(DateTime time, DateTime today) =>
        time.Date == today.Date ? "Hoje" : time.Date == today.Date.AddDays(-1) ? "Ontem" : time.ToString("dd/MM/yyyy");
}
