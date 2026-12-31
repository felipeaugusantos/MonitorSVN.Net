namespace MonitorSVN.Services;

public enum NoticePeriod { All, Today, Week }
public enum NoticeGroup { Day, Kind, Severity, None }

/// <summary>Filtros combinados da Central de avisos: tipo (cartao), gravidade, periodo e busca.</summary>
public sealed record NoticeQuery(NoticeChip Chip = NoticeChip.All, NoticeSeverity? Severity = null, NoticePeriod Period = NoticePeriod.All, string? Search = null);

/// <summary>Logica pura da Central de avisos: filtros, resumo, proximo nao lido, textos e grupos.</summary>
public static class NoticeView
{
    public static bool Matches(NoticeItem n, NoticeQuery q, DateTime today) =>
        NoticeFilter.Matches(n, q.Chip) && NoticeFilter.MatchesSearch(n, q.Search)
        && (q.Severity is not { } s || n.Severity == s)
        && q.Period switch
        {
            NoticePeriod.Today => n.Time.Date == today.Date,
            NoticePeriod.Week => n.Time.Date > today.Date.AddDays(-7),
            _ => true,
        };

    public static bool IsActive(NoticeQuery q) =>
        q.Chip != NoticeChip.All || q.Severity is not null || q.Period != NoticePeriod.All || !string.IsNullOrWhiteSpace(q.Search);

    public static string CountText(int shown, int total) => shown == total ? $"{total:N0} aviso(s)" : $"{shown:N0} de {total:N0} aviso(s)";

    /// <summary>"último aviso às 14:32" (ou a data); vazio sem avisos.</summary>
    public static string LastText(IReadOnlyList<NoticeItem> all)
    {
        if (all.Count == 0) return "";
        var last = all.Max(i => i.Time);
        return "último aviso " + (last.Date == DateTime.Today ? "às " + last.ToString("HH:mm") : "em " + last.ToString("dd/MM HH:mm"));
    }

    /// <summary>"5 não lidos · 2 erros · último aviso às 14:32" (erros = os ainda nao lidos).</summary>
    public static string Summary(IReadOnlyList<NoticeItem> all)
    {
        if (all.Count == 0) return "Nenhum aviso guardado.";
        var unread = all.Count(i => !i.Read);
        var errors = all.Count(i => !i.Read && i.Severity == NoticeSeverity.Error);
        var last = all.Max(i => i.Time);
        var head = unread == 0 ? "Tudo lido" : unread == 1 ? "1 não lido" : $"{unread} não lidos";
        var err = errors == 0 ? "" : errors == 1 ? " · 1 erro" : $" · {errors} erros";
        return $"{head}{err} · último aviso {(last.Date == DateTime.Today ? "às " + last.ToString("HH:mm") : "em " + last.ToString("dd/MM HH:mm"))}";
    }

    public static string WindowTitle(int unread) => unread > 0 ? $"Central de avisos ({unread})" : "Central de avisos";

    /// <summary>Proximo nao lido depois do atual, dando a volta na lista; nulo se nao houver nenhum.</summary>
    public static NoticeItem? NextUnread(IReadOnlyList<NoticeItem> shown, Guid? currentId)
    {
        if (shown.Count == 0) return null;
        var start = currentId is { } id ? shown.ToList().FindIndex(i => i.Id == id) : -1;
        for (var k = 1; k <= shown.Count; k++)
        {
            var item = shown[(start + k + shown.Count) % shown.Count];
            if (!item.Read && item.Id != currentId) return item;
        }
        return null;
    }

    /// <summary>Primeira linha do texto (cortada), para a prévia da lista.</summary>
    public static string Preview(string? text, int max = 100)
    {
        var line = (text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        return line.Length <= max ? line : line[..(max - 1)].TrimEnd() + "…";
    }

    /// <summary>"agora", "há 12 min", "há 3 h" (no mesmo dia) ou a hora/data.</summary>
    public static string Relative(DateTime time, DateTime now)
    {
        var d = now - time;
        if (d < TimeSpan.Zero) return time.ToString("HH:mm");
        if (d.TotalMinutes < 1) return "agora";
        if (d.TotalMinutes < 60) return $"há {(int)d.TotalMinutes} min";
        if (time.Date == now.Date && d.TotalHours < 6) return $"há {(int)d.TotalHours} h";
        return time.Date == now.Date ? time.ToString("HH:mm") : time.ToString("dd/MM HH:mm");
    }

    public static string SeveritySymbol(NoticeSeverity s) => s switch { NoticeSeverity.Error => "✕", NoticeSeverity.Warning => "⚠", _ => "ℹ" };

    public static string GroupKey(NoticeItem n, NoticeGroup g, DateTime today) => g switch
    {
        NoticeGroup.Day => NoticeFilter.DayLabel(n.Time, today),
        NoticeGroup.Kind => n.KindText,
        NoticeGroup.Severity => n.SeverityText,
        _ => "Todos os avisos",
    };

    public static string GroupLabel(string key, int count, int unread) =>
        $"{key} ({count})" + (unread > 0 ? $" · {unread} não lido(s)" : "");

    /// <summary>Volta do rotulo ("Hoje (3) · 2 não lido(s)") para a chave ("Hoje").</summary>
    public static string KeyOfLabel(string label)
    {
        var i = label.LastIndexOf(" (", StringComparison.Ordinal);
        return i < 0 ? label : label[..i];
    }

    public static string RetentionText(int count) =>
        $"Usando {count} de {NoticeCenter.MaxItems} avisos; ficam guardados por {NoticeCenter.MaxAge.Days} dias.";

    public static string UndoLabel(int secondsLeft) => $"Desfazer ({secondsLeft} s)";

    public static string SelectionText(int n) => n <= 1 ? "" : $"{n} avisos selecionados";

    public static string NewText(int k) => k == 1 ? "1 aviso novo chegou." : $"{k} avisos novos chegaram.";

    public static string EmptyText(bool anyItems, bool filtered) =>
        !anyItems ? "Nenhum aviso ainda.\nOs avisos de erro, demora, DDL e fechamento aparecem aqui."
        : filtered ? "Nenhum aviso com esses filtros ou busca.\nUse Limpar filtros (Ctrl+L) para ver todos."
        : "Nenhum aviso.";

    /// <summary>Texto para "Copiar tudo": titulo, meta e texto.</summary>
    public static string CopyAll(NoticeItem n) => $"{n.Title}{Environment.NewLine}{n.KindText} · {n.SeverityText} · {n.Time:dd/MM/yyyy HH:mm}{Environment.NewLine}{Environment.NewLine}{n.Text}";
}
