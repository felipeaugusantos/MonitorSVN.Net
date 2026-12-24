using MonitorSVN.Models;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class ReleaseSummaryTests
{
    private static LogEntry E(string version, BuildStatus st = BuildStatus.Generated) =>
        new() { Version = version, Status = st, Timestamp = DateTime.Now };

    private static readonly string[] Jobs =
    {
        "379.48.2.30.74.150.100.19", "379.48.2.30.74.150.100.20", "379.48.2.30.74.150.100.21", "379.48.2.30.74.150.101.5"
    };

    [Fact]
    public void Latest_and_older_releases_are_counted_per_version()
    {
        var s = ReleaseSummary.Calculate(new[]
        {
            E("379.48.2.30.74.150.100.19"), E("379.48.2.30.74.150.100.21"), E("379.48.2.30.74.150.101.5"), E("379.48.2.30.74.150.100.21")
        }, Jobs);
        Assert.Equal(3, s.Versions);
        Assert.Equal(2, s.LatestCount);
        Assert.Equal(1, s.OlderCount);
        Assert.True(s.FromJenkins);
        var row = Assert.Single(s.Rows, r => r.Group.EndsWith("100"));
        Assert.Equal("379.48.2.30.74.150.100.21", row.Latest);
        Assert.Equal(2, row.Generated);
        Assert.Contains("→ VERSOES", row.Where);
        Assert.Contains(".19 → _VERSOES_INDIVIDUAIS", row.Where);
    }

    [Fact]
    public void Only_old_releases_generated_say_the_latest_is_missing()
    {
        var s = ReleaseSummary.Calculate(new[] { E("379.48.2.30.74.150.100.19") }, Jobs);
        Assert.Equal(0, s.LatestCount);
        Assert.Equal(1, s.OlderCount);
        Assert.Contains("não foi gerada", s.Rows[0].Where);
        Assert.Equal("379.48.2.30.74.150.100.21", s.Rows[0].Latest);
    }

    [Fact]
    public void Without_jenkins_the_latest_is_the_highest_generated()
    {
        var s = ReleaseSummary.Calculate(new[] { E("379.48.2.30.74.150.100.19"), E("379.48.2.30.74.150.100.20") }, null);
        Assert.False(s.FromJenkins);
        Assert.Equal(1, s.LatestCount);
        Assert.Equal(1, s.OlderCount);
    }

    [Fact]
    public void Non_generated_and_names_without_build_are_handled()
    {
        var s = ReleaseSummary.Calculate(new[] { E("379.48.2.30.74.150.100.21", BuildStatus.Error), E("379.48.2.40.5") }, Jobs);
        Assert.Equal(0, s.Versions);
        Assert.Equal(1, s.Unknown);
        Assert.Empty(s.Rows);
    }
}
