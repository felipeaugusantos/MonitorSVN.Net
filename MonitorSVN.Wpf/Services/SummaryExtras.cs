using MonitorSVN.Models;

namespace MonitorSVN.Services;

/// <summary>Grupos de commits que o Resumo mostra ao clicar num indicador.</summary>
public enum SummaryGroup { Commits, Generated, Errors, InProgress }

/// <summary>Quem e a "melhora" ao comparar dois periodos: mais commits nao e bom nem ruim; mais erros e ruim; mais gerados e bom.</summary>
public enum Trend { Neutral, Better, Worse }

/// <summary>Variacao entre o periodo atual e o anterior, em texto ("▲ 12%") e se e boa, ruim ou neutra.</summary>
public sealed record Variation(string Text, Trend Trend);

public static class SummaryExtras
{
    /// <summary>
    /// Variacao de <paramref name="current"/> em relacao a <paramref name="previous"/>. Nulo quando nao ha base
    /// (anterior zero ou ausente). <paramref name="higherIsWorse"/>: true para erros e tempos; null para o que nao e bom nem ruim.
    /// </summary>
    public static Variation? Compare(double? current, double? previous, bool? higherIsWorse)
    {
        if (current is not { } c || previous is not { } p || p <= 0) return null;
        var pct = (c - p) / p;
        if (Math.Abs(pct) < 0.005) return new Variation("= igual", Trend.Neutral);
        var up = pct > 0;
        var trend = higherIsWorse is not { } worse ? Trend.Neutral : up == worse ? Trend.Worse : Trend.Better;
        return new Variation($"{(up ? "▲" : "▼")} {Math.Abs(pct):P0}", trend);
    }

    /// <summary>
    /// O historico cobre o periodo anterior a <paramref name="from"/>? So entao a comparacao faz sentido
    /// (senao o "anterior" seria so a parte do historico que ainda nao existia).
    /// </summary>
    public static bool CoversPrevious(IEnumerable<LogEntry> entries, DateTime from, int days)
    {
        var prevFrom = from.Date.AddDays(-days);
        var oldest = entries.Select(e => (DateTime?)e.Timestamp.Date).Min();
        return oldest is { } o && o <= prevFrom;
    }

    /// <summary>Texto do periodo de comparacao: "dia anterior", "7 dias antes".</summary>
    public static string PreviousLabel(int days) => days <= 1 ? "dia anterior" : $"{days} dias antes";

    /// <summary>Commits do grupo no intervalo, do mais novo para o mais antigo.</summary>
    public static List<LogEntry> Select(IEnumerable<LogEntry> entries, DateTime from, DateTime to, SummaryGroup group) =>
        entries.Where(e => e.Timestamp.Date >= from.Date && e.Timestamp.Date <= to.Date && group switch
            {
                SummaryGroup.Generated => e.Status == BuildStatus.Generated,
                SummaryGroup.Errors => e.Status == BuildStatus.Error,
                SummaryGroup.InProgress => e.Status == BuildStatus.InProgress,
                _ => true
            })
            .OrderByDescending(e => e.Timestamp).ThenByDescending(e => e.RevisionNumber).ToList();

    public static string GroupTitle(SummaryGroup g) => g switch
    {
        SummaryGroup.Generated => "Gerados",
        SummaryGroup.Errors => "Erros",
        SummaryGroup.InProgress => "Em andamento",
        _ => "Commits"
    };

    /// <summary>Autores cujo nome contem o texto (sem diferenciar maiusculas); texto vazio devolve todos.</summary>
    public static List<AuthorStat> FilterAuthors(IEnumerable<AuthorStat> authors, string? search)
    {
        var q = search?.Trim() ?? "";
        return authors.Where(a => q.Length == 0 || a.Author.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>Filtro da secao Releases: todas, so as versoes cuja ultima release foi gerada, ou so as que tem apenas anteriores.</summary>
    public enum ReleaseFilter { All, Latest, OlderOnly }

    public static List<ReleaseRow> FilterReleases(IEnumerable<ReleaseRow> rows, ReleaseFilter filter, string? search)
    {
        var q = search?.Trim() ?? "";
        return rows.Where(r => filter switch
            {
                ReleaseFilter.Latest => r.HasLatest,
                ReleaseFilter.OlderOnly => !r.HasLatest,
                _ => true
            } && (q.Length == 0 || r.Group.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Latest.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    /// <summary>Texto curto com os indicadores, para colar em e-mail ou chat.</summary>
    public static string SummaryText(Summary s)
    {
        var period = s.From == s.To ? s.From.ToString("dd/MM/yyyy") : $"{s.From:dd/MM/yyyy} a {s.To:dd/MM/yyyy}";
        var lines = new List<string>
        {
            $"Resumo do Monitor SVN — {period}",
            $"Commits: {s.Commits} ({s.ByDay.Count} dia(s) com commit)",
            $"Gerados: {s.Generated}",
            s.ErrorRate is { } r ? $"Erros: {s.Errors} (taxa {r:P0})" : $"Erros: {s.Errors}",
            $"Em andamento: {s.InProgress} · Pendentes: {s.Pending} · Ignorados: {s.Ignored}",
            $"Tempo médio de geração: {SummaryCalculator.Format(s.AvgBuild)}",
            $"Commit até pronto: {SummaryCalculator.Format(s.AvgCommitToReady)}"
        };
        if (s.ByDay.FirstOrDefault(d => d.IsWorst) is { } w) lines.Add($"Dia com mais erros: {w.Day:dd/MM/yyyy} ({w.Errors})");
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>Valida o intervalo escolhido: de &lt;= ate, ate nao no futuro, dentro dos dias de historico. Devolve a mensagem de erro ou nulo.</summary>
    public static string? ValidateRange(DateTime? from, DateTime? to, DateTime today, int historyDays)
    {
        if (from is null || to is null) return "Escolha as duas datas.";
        if (from > to) return "A data inicial não pode ser depois da final.";
        if (to.Value.Date > today.Date) return "A data final não pode ser no futuro.";
        if (from.Value.Date < today.Date.AddDays(-(historyDays - 1))) return $"O histórico guarda só {historyDays} dias: escolha uma data a partir de {today.Date.AddDays(-(historyDays - 1)):dd/MM/yyyy}.";
        return null;
    }
}
