using MonitorSVN.Models;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class DestinationCheckTests
{
    private static readonly string[] Roots = { CopyRules.DefaultTargetRoots[0], CopyRules.IndividualRoot };

    [Fact]
    public void One_match_is_ok_and_shows_path_relative_to_the_root()
    {
        var found = new[] { Roots[0] + @"\74.150\X" };
        var i = DestinationCheck.Describe("X", false, Roots, found);
        Assert.Equal(DestLevel.Ok, i.Level);
        Assert.Contains(@"74.150\X", i.Text);
        Assert.DoesNotContain("citel", i.Text);
        Assert.Contains(found[0], i.Tip);
    }

    [Fact]
    public void Several_matches_warn_and_list_them()
    {
        var i = DestinationCheck.Describe("X", true, Roots, new[] { Roots[0] + @"\a\X", Roots[0] + @"\b\X" });
        Assert.Equal(DestLevel.Multiple, i.Level);
        Assert.Contains("2 destinos", i.Text);
        Assert.Contains(@"\b\X", i.Tip);
    }

    [Fact]
    public void No_match_is_missing()
    {
        var i = DestinationCheck.Describe("X", false, Roots, Array.Empty<string>());
        Assert.Equal(DestLevel.Missing, i.Level);
        Assert.Contains("sem pasta de destino", i.Text);
    }

    [Fact]
    public void Only_generated_closed_non_dismissed_entries_are_ready()
    {
        var e = new LogEntry { Status = BuildStatus.Generated, LocalState = FolderState.Closed };
        Assert.True(DestinationCheck.IsReady(e, false));
        Assert.False(DestinationCheck.IsReady(e, true));
        e.Dismissed = true;
        Assert.False(DestinationCheck.IsReady(e, false));
        e.Dismissed = false; e.Status = BuildStatus.Pending;
        Assert.False(DestinationCheck.IsReady(e, false));
    }
}
