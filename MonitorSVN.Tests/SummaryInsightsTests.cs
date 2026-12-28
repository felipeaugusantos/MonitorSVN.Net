using MonitorSVN.Models;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class SummaryInsightsTests
{
    private static LogEntry E(string author, DateTime ts, BuildStatus st, string rev = "1") =>
        new() { Author = author, Timestamp = ts, Status = st, Revision = rev, Version = "v" };

    private static readonly DateTime D = new(2026, 1, 7);

    private static List<LogEntry> Data() =>
    [
        E("ana", D, BuildStatus.Generated, "1"), E("ana", D, BuildStatus.Error, "2"), E("bia", D.AddDays(-1), BuildStatus.Error, "3"),
        E("bia", D.AddDays(-1), BuildStatus.Error, "4"), E("bia", D.AddDays(-2), BuildStatus.Generated, "5"),
        E("cai", D.AddDays(-8), BuildStatus.Generated, "6"),
    ];

    [Fact]
    public void Headline_mentions_errors_comparison_and_attention_points()
    {
        var s = SummaryCalculator.Calculate(Data(), D.AddDays(-2), D);
        var prev = SummaryCalculator.Calculate(Data(), D.AddDays(-5), D.AddDays(-3));
        var h = SummaryInsights.Headline(s, prev, "3 dias antes");
        Assert.Contains("5 commit(s)", h.Text);
        Assert.Contains("3 erro(s)", h.Text);
        Assert.Contains("5 commit(s) a mais que 3 dias antes", h.Text);
        Assert.Contains(h.Attention, a => a.StartsWith("Pior dia: 06/01"));
        Assert.Contains(h.Attention, a => a.StartsWith("Mais erros: bia (2 de 3"));
    }

    [Fact]
    public void Headline_without_errors_says_so()
    {
        var s = SummaryCalculator.Calculate([E("ana", D, BuildStatus.Generated)], D, D);
        var h = SummaryInsights.Headline(s, null, "dia anterior");
        Assert.Contains("nenhum erro", h.Text);
        Assert.DoesNotContain("a mais", h.Text);
        Assert.Contains("Sem pontos de atenção", h.Attention[0]);
    }

    [Fact]
    public void Daily_series_fills_every_day_and_previous_shifts_back()
    {
        var cur = SummaryInsights.DailySeries(Data(), D.AddDays(-2), 3, 0);
        Assert.Equal([1, 2, 2], cur);
        Assert.Equal([1, 0, 1], SummaryInsights.DailySeries(Data(), D.AddDays(-2), 3, 1));
        Assert.Equal([0, 2, 1], SummaryInsights.DailySeries(Data(), D.AddDays(-2), 3, 2));
        // periodo anterior de D-2..D (3 dias) = D-5..D-3: nenhum commit
        Assert.Equal([0, 0, 0], SummaryInsights.PreviousSeries(Data(), D.AddDays(-2), 3, 0));
        // periodo anterior de D-2..D (3 dias) olhando D-8..D-6 quando o inicio e D-5
        Assert.Equal([1, 0, 0], SummaryInsights.PreviousSeries(Data(), D.AddDays(-5), 3, 0));
    }

    [Fact]
    public void Axis_ticks_include_first_and_last()
    {
        var t = SummaryInsights.AxisTicks(new DateTime(2026, 1, 1), 30, 6);
        Assert.Equal(6, t.Count);
        Assert.Equal((0, "01/01"), t[0]);
        Assert.Equal((29, "30/01"), t[^1]);
        Assert.Equal(7, SummaryInsights.AxisLabelCount(7));
        Assert.Equal(6, SummaryInsights.AxisLabelCount(30));
        Assert.Equal(2, SummaryInsights.AxisTicks(new DateTime(2026, 1, 1), 2, 6).Count);
    }

    [Fact]
    public void Author_filter_and_drilldown_lists()
    {
        var s = SummaryCalculator.Calculate(Data(), D.AddDays(-2), D);
        Assert.Equal(["bia", "ana"], SummaryInsights.FilterAuthors(s.ByAuthor, "", true).Select(a => a.Author).OrderByDescending(x => x == "bia").ToList());
        Assert.Single(SummaryInsights.FilterAuthors(s.ByAuthor, "an", false));
        Assert.Equal(2, SummaryInsights.ForDay(Data(), D).Count);
        Assert.Equal(3, SummaryInsights.ForAuthor(Data(), D.AddDays(-2), D, "BIA").Count);
    }

    [Fact]
    public void Report_text_and_tsv()
    {
        var s = SummaryCalculator.Calculate(Data(), D.AddDays(-2), D);
        var plain = SummaryInsights.ReportText(s, false, false, null);
        Assert.DoesNotContain("Por dia", plain);
        var full = SummaryInsights.ReportText(s, true, true, [new ReleaseRow("g", "g.2", 1, "x")]);
        Assert.Contains("Por dia:", full);
        Assert.Contains("Por autor:", full);
        Assert.Contains("Releases:", full);
        var tsv = SummaryInsights.Tsv(s, "days").Split(Environment.NewLine);
        Assert.Equal("Dia\tCommits\tGerados\tErros\tTempo médio", tsv[0]);
        Assert.Equal(4, tsv.Length);
        Assert.StartsWith("Autor\tCommits", SummaryInsights.Tsv(s, "authors"));
    }

    [Fact]
    public void File_name_and_period_stepping()
    {
        Assert.Equal("MonitorSVN-porDia-20260101-20260107.csv", SummaryInsights.ExportFileName("porDia", new DateTime(2026, 1, 1), new DateTime(2026, 1, 7)));
        Assert.Equal(0, SummaryInsights.StepPeriod(0, -1, 4));
        Assert.Equal(3, SummaryInsights.StepPeriod(3, 1, 4));
        Assert.Equal(2, SummaryInsights.StepPeriod(1, 1, 4));
        Assert.Equal("pior", SummaryInsights.VariationWord(new Variation("x", Trend.Worse)));
        Assert.Equal("", SummaryInsights.VariationWord(new Variation("x", Trend.Neutral)));
    }
}
