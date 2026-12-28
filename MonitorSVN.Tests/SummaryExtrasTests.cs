using MonitorSVN.Models;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class SummaryExtrasTests
{
    private static readonly DateTime Today = new(2026, 12, 28);

    private static LogEntry E(int daysAgo, BuildStatus status, string author = "ana", string rev = "1", string version = "379.48.2.30.1") =>
        new() { Revision = rev, Author = author, Version = version, Status = status, Timestamp = Today.AddDays(-daysAgo).AddHours(10) };

    [Theory]
    [InlineData(12, 10, null, "▲ 20%", Trend.Neutral)]
    [InlineData(12, 10, true, "▲ 20%", Trend.Worse)]
    [InlineData(12, 10, false, "▲ 20%", Trend.Better)]
    [InlineData(5, 10, true, "▼ 50%", Trend.Better)]
    [InlineData(5, 10, false, "▼ 50%", Trend.Worse)]
    [InlineData(10, 10, true, "= igual", Trend.Neutral)]
    public void Compare_describes_direction_and_whether_it_is_good(double cur, double prev, bool? higherIsWorse, string text, Trend trend)
    {
        var v = SummaryExtras.Compare(cur, prev, higherIsWorse);
        Assert.NotNull(v);
        Assert.Equal(text, v!.Text);
        Assert.Equal(trend, v.Trend);
    }

    [Fact]
    public void Compare_has_no_answer_without_a_base()
    {
        Assert.Null(SummaryExtras.Compare(5, 0, true));
        Assert.Null(SummaryExtras.Compare(5, null, true));
        Assert.Null(SummaryExtras.Compare(null, 5, true));
    }

    [Fact]
    public void CoversPrevious_needs_history_back_to_the_start_of_the_previous_period()
    {
        var from = Today.AddDays(-6);   // 7 dias: o anterior comeca 14 dias atras
        Assert.False(SummaryExtras.CoversPrevious(new[] { E(8, BuildStatus.Generated) }, from, 7));
        Assert.True(SummaryExtras.CoversPrevious(new[] { E(13, BuildStatus.Generated), E(2, BuildStatus.Generated) }, from, 7));
        Assert.False(SummaryExtras.CoversPrevious(Array.Empty<LogEntry>(), from, 7));
    }

    [Fact]
    public void Select_returns_the_group_of_the_range_newest_first()
    {
        var entries = new[]
        {
            E(0, BuildStatus.Error, rev: "10"), E(0, BuildStatus.Generated, rev: "11"), E(1, BuildStatus.Error, rev: "9"),
            E(5, BuildStatus.Error, rev: "5"), E(2, BuildStatus.InProgress, rev: "8")
        };
        var errors = SummaryExtras.Select(entries, Today.AddDays(-2), Today, SummaryGroup.Errors);
        Assert.Equal(new[] { "10", "9" }, errors.Select(e => e.Revision));
        Assert.Equal(4, SummaryExtras.Select(entries, Today.AddDays(-2), Today, SummaryGroup.Commits).Count);
        Assert.Single(SummaryExtras.Select(entries, Today.AddDays(-2), Today, SummaryGroup.InProgress));
        Assert.Single(SummaryExtras.Select(entries, Today.AddDays(-2), Today, SummaryGroup.Generated));
    }

    [Fact]
    public void Calculate_by_range_matches_the_days_version_and_marks_the_worst_day()
    {
        var entries = new[] { E(0, BuildStatus.Error), E(1, BuildStatus.Error), E(1, BuildStatus.Error), E(1, BuildStatus.Generated), E(9, BuildStatus.Error) };
        var byDays = SummaryCalculator.Calculate(entries, Today, 3);
        var byRange = SummaryCalculator.Calculate(entries, Today.AddDays(-2), Today);
        Assert.Equal(byDays.Commits, byRange.Commits);
        Assert.Equal(4, byRange.Commits);
        Assert.Equal(3, byRange.Days);
        Assert.Equal(Today, byRange.To);
        var worst = Assert.Single(byRange.ByDay, d => d.IsWorst);
        Assert.Equal(Today.AddDays(-1), worst.Day);
        Assert.Contains("mais erros", worst.DayText);
        Assert.DoesNotContain(SummaryCalculator.Calculate(new[] { E(0, BuildStatus.Generated) }, Today, 1).ByDay, d => d.IsWorst);
    }

    [Fact]
    public void Authors_are_filtered_by_name_ignoring_case()
    {
        var authors = new[] { new AuthorStat("Ana Souza", 3, 1), new AuthorStat("bia", 2, 0) };
        Assert.Equal(2, SummaryExtras.FilterAuthors(authors, "").Count);
        Assert.Equal("Ana Souza", Assert.Single(SummaryExtras.FilterAuthors(authors, " SOUZA ")).Author);
        Assert.Empty(SummaryExtras.FilterAuthors(authors, "zzz"));
    }

    [Fact]
    public void Releases_are_filtered_by_state_and_search()
    {
        var rows = new[]
        {
            new ReleaseRow("379.48.2.30", "379.48.2.30.9", 2, "x", HasLatest: true),
            new ReleaseRow("379.50.1.10", "379.50.1.10.4", 1, "y", HasLatest: false)
        };
        Assert.Equal(2, SummaryExtras.FilterReleases(rows, SummaryExtras.ReleaseFilter.All, null).Count);
        Assert.Equal("379.48.2.30", Assert.Single(SummaryExtras.FilterReleases(rows, SummaryExtras.ReleaseFilter.Latest, "")).Group);
        Assert.Equal("379.50.1.10", Assert.Single(SummaryExtras.FilterReleases(rows, SummaryExtras.ReleaseFilter.OlderOnly, "")).Group);
        Assert.Single(SummaryExtras.FilterReleases(rows, SummaryExtras.ReleaseFilter.All, "50.1"));
    }

    [Fact]
    public void Range_validation_rejects_bad_intervals()
    {
        Assert.Null(SummaryExtras.ValidateRange(Today.AddDays(-5), Today, Today, 90));
        Assert.NotNull(SummaryExtras.ValidateRange(null, Today, Today, 90));
        Assert.NotNull(SummaryExtras.ValidateRange(Today, Today.AddDays(-1), Today, 90));
        Assert.NotNull(SummaryExtras.ValidateRange(Today.AddDays(-1), Today.AddDays(1), Today, 90));
        Assert.NotNull(SummaryExtras.ValidateRange(Today.AddDays(-90), Today, Today, 90));
        Assert.Null(SummaryExtras.ValidateRange(Today.AddDays(-89), Today, Today, 90));
    }

    [Fact]
    public void Summary_text_and_csvs_carry_the_numbers()
    {
        var entries = new[] { E(0, BuildStatus.Error, "ana"), E(0, BuildStatus.Generated, "ana"), E(1, BuildStatus.Generated, "bia") };
        var s = SummaryCalculator.Calculate(entries, Today.AddDays(-1), Today);
        var text = SummaryExtras.SummaryText(s);
        Assert.Contains("Commits: 3", text);
        Assert.Contains("Gerados: 2", text);
        Assert.Contains("Erros: 1", text);

        var byDay = CsvExporter.BuildByDay(s).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, byDay.Length);   // cabecalho + 2 dias
        Assert.StartsWith("Dia;Commits;Gerados;Erros", byDay[0]);
        var byAuthor = CsvExporter.BuildByAuthor(s).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, byAuthor.Length);   // cabecalho + 2 autores
        Assert.Contains(byAuthor, l => l.StartsWith("ana;2;1;"));
    }

    [Fact]
    public void Csv_by_range_equals_csv_by_days()
    {
        var entries = new[] { E(0, BuildStatus.Error), E(2, BuildStatus.Generated), E(10, BuildStatus.Error) };
        Assert.Equal(CsvExporter.Build(entries, Today, 3), CsvExporter.Build(entries, Today.AddDays(-2), Today));
    }
}
