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

    [Fact]
    public void Expanding_a_group_reveals_commits_the_active_card_would_hide()
    {
        var parent = E(BuildStatus.InProgress);
        var child = E(BuildStatus.Generated);
        child.IsChild = true;
        var day = DateTime.Today;
        parent.Timestamp = child.Timestamp = day;

        // cartao "Em andamento": o commit gerado do mesmo grupo fica escondido enquanto o grupo esta recolhido...
        Assert.True(ListFilter.ShowRow(parent, ListChip.Running, false, false, true, day));
        Assert.False(ListFilter.ShowRow(child, ListChip.Running, false, false, false, day));
        // ...e aparece quando o grupo e expandido (era o bug: a seta nao fazia nada)
        Assert.True(ListFilter.ShowRow(child, ListChip.Running, false, false, true, day));

        // sem cartao: recolhido esconde, expandido mostra, e o dia escolhido vale
        Assert.False(ListFilter.ShowRow(child, ListChip.All, false, false, false, day));
        Assert.True(ListFilter.ShowRow(child, ListChip.All, false, false, true, day));
        Assert.False(ListFilter.ShowRow(child, ListChip.All, false, false, true, day.AddDays(-1)));

        // busca: so o que casa com a busca (e com o cartao), em qualquer dia
        Assert.True(ListFilter.ShowRow(child, ListChip.All, true, true, false, day.AddDays(-1)));
        Assert.False(ListFilter.ShowRow(child, ListChip.All, true, false, true, day));
        Assert.False(ListFilter.ShowRow(child, ListChip.Running, true, true, true, day));
    }

    [Fact]
    public void Active_card_respects_the_chosen_day_and_shows_every_day_when_none_chosen()
    {
        var today = DateTime.Today;
        var e = E(BuildStatus.InProgress);
        e.Timestamp = today.AddHours(10);
        // Ontem escolhido com o cartao "Em andamento": o registro de hoje nao aparece
        Assert.False(ListFilter.ShowRow(e, ListChip.Running, false, false, true, today.AddDays(-1)));
        Assert.True(ListFilter.ShowRow(e, ListChip.Running, false, false, true, today));
        // dia nao escolhido (nulo): o cartao olha todos os dias
        Assert.True(ListFilter.ShowRow(e, ListChip.Running, false, false, true, null));
        // cartao que nao casa continua escondido, em qualquer dia
        Assert.False(ListFilter.ShowRow(e, ListChip.Errors, false, false, true, null));
    }
}
