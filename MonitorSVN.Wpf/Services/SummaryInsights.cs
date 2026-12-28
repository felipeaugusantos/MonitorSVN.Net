using System.Text;
using MonitorSVN.Models;

namespace MonitorSVN.Services;

/// <summary>Leitura do periodo em uma frase e pontos de atencao (Resumo).</summary>
public sealed record Insight(string Text, IReadOnlyList<string> Attention);

/// <summary>Logica pura do Resumo: frase do periodo, series diarias, eixo, filtros extras, textos para copiar e nomes de arquivo.</summary>
public static class SummaryInsights
{
    public static Insight Headline(Summary s, Summary? prev, string against)
    {
        var parts = new List<string> { $"{s.Commits} commit(s)" };
        parts.Add(s.Errors == 0 ? "nenhum erro" : s.ErrorRate is { } r ? $"{s.Errors} erro(s) (taxa {r:P0})" : $"{s.Errors} erro(s)");
        if (s.AvgBuild is not null) parts.Add($"tempo médio {SummaryCalculator.Format(s.AvgBuild)}");
        var text = string.Join(", ", parts) + ".";
        if (prev is not null && prev.Commits != s.Commits)
        {
            var d = Math.Abs(s.Commits - prev.Commits);
            text += $" {d} commit(s) a {(s.Commits > prev.Commits ? "mais" : "menos")} que {against}.";
        }

        var att = new List<string>();
        if (s.ByDay.FirstOrDefault(x => x.IsWorst) is { } w) att.Add($"Pior dia: {w.Day:dd/MM} ({w.Errors} erro(s))");
        if (s.ByAuthor.Where(a => a.Errors > 0).OrderByDescending(a => a.Errors).ThenByDescending(a => a.RateValue).FirstOrDefault() is { } a2)
            att.Add($"Mais erros: {a2.Author} ({a2.Errors} de {a2.Commits} commit(s))");
        if (s.InProgress > 0) att.Add($"{s.InProgress} em andamento agora");
        if (att.Count == 0 && s.Generated > 0) att.Add("Sem pontos de atenção neste período.");
        return new Insight(text, att);
    }

    /// <summary>Quantidade por dia do periodo (um valor por dia, inclusive os sem commit). mode: 0 commits, 1 gerados, 2 erros.</summary>
    public static int[] DailySeries(IEnumerable<LogEntry> entries, DateTime from, int days, int mode)
    {
        var result = new int[Math.Max(0, days)];
        foreach (var e in entries)
        {
            var i = (e.Timestamp.Date - from.Date).Days;
            if (i < 0 || i >= result.Length) continue;
            if (mode == 0 || (mode == 1 && e.Status == BuildStatus.Generated) || (mode == 2 && e.Status == BuildStatus.Error)) result[i]++;
        }
        return result;
    }

    /// <summary>Mesma serie para o periodo imediatamente anterior (mesmo numero de dias).</summary>
    public static int[] PreviousSeries(IEnumerable<LogEntry> entries, DateTime from, int days, int mode) =>
        DailySeries(entries, from.Date.AddDays(-days), days, mode);

    public static double Average(IReadOnlyCollection<int> series) => series.Count == 0 ? 0 : series.Average();

    /// <summary>Marcas do eixo de datas: ate <paramref name="max"/> posicoes (indice do dia e texto), incluindo o primeiro e o ultimo dia.</summary>
    public static List<(int Index, string Text)> AxisTicks(DateTime from, int days, int max)
    {
        var k = Math.Max(2, Math.Min(Math.Min(max, days), 12));
        if (days <= 1) return [(0, from.ToString("dd/MM"))];
        var list = new List<(int, string)>();
        for (var i = 0; i < k; i++)
        {
            var idx = (int)Math.Round(i * (days - 1) / (double)(k - 1));
            list.Add((idx, from.AddDays(idx).ToString("dd/MM")));
        }
        return list;
    }

    /// <summary>Quantos rotulos de data cabem: poucos para periodos curtos, mais para os longos.</summary>
    public static int AxisLabelCount(int days) => days <= 7 ? days : days <= 31 ? 6 : 7;

    public static string VariationWord(Variation v) => v.Trend switch { Trend.Better => "melhor", Trend.Worse => "pior", _ => "" };

    public static List<LogEntry> ForDay(IEnumerable<LogEntry> entries, DateTime day) =>
        entries.Where(e => e.Timestamp.Date == day.Date).OrderByDescending(e => e.Timestamp).ThenByDescending(e => e.RevisionNumber).ToList();

    public static List<LogEntry> ForAuthor(IEnumerable<LogEntry> entries, DateTime from, DateTime to, string author) =>
        entries.Where(e => e.Timestamp.Date >= from.Date && e.Timestamp.Date <= to.Date && string.Equals(e.Author, author, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(e => e.Timestamp).ThenByDescending(e => e.RevisionNumber).ToList();

    public static List<AuthorStat> FilterAuthors(IEnumerable<AuthorStat> authors, string? search, bool onlyWithErrors) =>
        SummaryExtras.FilterAuthors(authors, search).Where(a => !onlyWithErrors || a.Errors > 0).ToList();

    /// <summary>Proximo periodo pronto ao apertar seta (0..3); o "escolher datas" (4) fica fora do circuito.</summary>
    public static int StepPeriod(int current, int direction, int count) => Math.Clamp(current + direction, 0, count - 1);

    // ------------------------------------------------------------ copiar e exportar

    public static string ReportText(Summary s, bool byDay, bool byAuthor, IReadOnlyList<ReleaseRow>? releases)
    {
        var sb = new StringBuilder(SummaryExtras.SummaryText(s));
        if (byDay && s.ByDay.Count > 0)
        {
            sb.AppendLine().AppendLine().Append("Por dia:");
            foreach (var d in s.ByDay) sb.AppendLine().Append($"  {d.Day:dd/MM} — {d.Commits} commit(s), {d.Generated} gerado(s), {d.Errors} erro(s)");
        }
        if (byAuthor && s.ByAuthor.Count > 0)
        {
            sb.AppendLine().AppendLine().Append("Por autor:");
            foreach (var a in s.ByAuthor) sb.AppendLine().Append($"  {a.Author} — {a.Commits} commit(s), {a.Errors} com erro ({a.RateText})");
        }
        if (releases is { Count: > 0 })
        {
            sb.AppendLine().AppendLine().Append("Releases:");
            foreach (var r in releases) sb.AppendLine().Append($"  {r.Group} — última {r.Latest} ({r.StateText})");
        }
        return sb.ToString();
    }

    /// <summary>Tabela separada por TAB, para colar direto no Excel ou e-mail. kind: "days" ou "authors".</summary>
    public static string Tsv(Summary s, string kind)
    {
        var sb = new StringBuilder();
        if (kind == "authors")
        {
            sb.Append("Autor\tCommits\tCom erro\tTaxa de erro");
            foreach (var a in s.ByAuthor) sb.AppendLine().Append($"{Clean(a.Author)}\t{a.Commits}\t{a.Errors}\t{a.RateText}");
        }
        else
        {
            sb.Append("Dia\tCommits\tGerados\tErros\tTempo médio");
            foreach (var d in s.ByDay) sb.AppendLine().Append($"{d.Day:dd/MM/yyyy}\t{d.Commits}\t{d.Generated}\t{d.Errors}\t{d.AvgText}");
        }
        return sb.ToString();
    }

    private static string Clean(string t) => t.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

    /// <summary>"MonitorSVN-porDia-20260101-20260107.csv".</summary>
    public static string ExportFileName(string prefix, DateTime from, DateTime to) =>
        $"MonitorSVN-{prefix}-{from:yyyyMMdd}-{to:yyyyMMdd}.csv";
}
