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

public class DestinationReleaseRuleTests
{
    private static readonly string[] Roots = { CopyRules.DefaultTargetRoots[0], CopyRules.IndividualRoot };

    [Fact]
    public void Latest_release_found_in_versoes_is_ok_and_tip_explains_the_rule()
    {
        var i = DestinationCheck.Describe("X", true, Roots, new[] { Roots[0] + @"\c\X" }, ReleaseVerdict.Latest, "X");
        Assert.Equal(DestLevel.Ok, i.Level);
        Assert.Contains("VERSOES", i.Tip);
    }

    [Fact]
    public void Old_release_found_in_versoes_is_flagged()
    {
        var i = DestinationCheck.Describe("X", true, Roots, new[] { Roots[0] + @"\c\X" }, ReleaseVerdict.NotLatest, "Y");
        Assert.Equal(DestLevel.Multiple, i.Level);
        Assert.Contains("não é a última", i.Text);
        Assert.Contains("Y", i.Tip);
    }

    [Fact]
    public void Latest_release_found_in_individuais_is_flagged_and_old_one_there_is_ok()
    {
        var path = new[] { Roots[1] + @"\02.30.74-150\X" };
        Assert.Equal(DestLevel.Multiple, DestinationCheck.Describe("X", true, Roots, path, ReleaseVerdict.Latest, "X").Level);
        Assert.Equal(DestLevel.Ok, DestinationCheck.Describe("X", true, Roots, path, ReleaseVerdict.NotLatest, "Y").Level);
    }

    [Fact]
    public void Unknown_verdict_behaves_as_before()
    {
        var i = DestinationCheck.Describe("X", true, Roots, new[] { Roots[0] + @"\c\X" });
        Assert.Equal(DestLevel.Ok, i.Level);
        Assert.DoesNotContain("release", i.Tip);
    }
}
