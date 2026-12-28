using MonitorSVN.Models;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class ListFilterTests
{
    private static LogEntry E(BuildStatus s) => new() { Revision = "1", Version = "v", Status = s };

    [Fact]
    public void Chips_match_by_status()
    {
        Assert.True(ListFilter.Matches(E(BuildStatus.InProgress), ListChip.Running));
        Assert.False(ListFilter.Matches(E(BuildStatus.Generated), ListChip.Running));
        Assert.True(ListFilter.Matches(E(BuildStatus.Error), ListChip.Errors));
        Assert.True(ListFilter.Matches(E(BuildStatus.Pending), ListChip.All));
    }

    [Fact]
    public void Ready_needs_generated_and_closed_folder()
    {
        var e = E(BuildStatus.Generated);
        Assert.False(ListFilter.Matches(e, ListChip.Ready));
        e.LocalState = FolderState.Closed;
        Assert.True(ListFilter.Matches(e, ListChip.Ready));
    }

    [Fact]
    public void Count_ignores_dismissed()
    {
        var a = E(BuildStatus.Error); var b = E(BuildStatus.Error); b.Dismissed = true;
        Assert.Equal(1, ListFilter.Count([a, b], ListChip.Errors));
        Assert.Equal(1, ListFilter.Count([a, b], ListChip.All));
    }

    [Fact]
    public void Generation_text()
    {
        var d = new DateTime(2026, 12, 24, 11, 39, 0);
        Assert.Equal("—", ListFilter.Generation(null, null, BuildStatus.Pending));
        Assert.Equal("11:39 → em andamento", ListFilter.Generation(d, null, BuildStatus.InProgress));
        Assert.Equal("11:39 → 12:12, 33 min", ListFilter.Generation(d, d.AddMinutes(33), BuildStatus.Generated));
        Assert.Equal("11:39 → 11:39, <1 min", ListFilter.Generation(d, d, BuildStatus.Error));
    }

    [Fact]
    public void Entry_exposes_commit_text_and_close_shortcut()
    {
        var e = E(BuildStatus.Generated);
        e.Timestamp = new DateTime(2026, 12, 24, 11, 36, 0);
        Assert.Equal("24/12 11:36", e.CommitText);
        Assert.False(e.CanClose);
        e.CanCloseCloud = true;
        Assert.True(e.CanClose);
    }
}
