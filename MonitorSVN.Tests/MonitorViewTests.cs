using MonitorSVN.Models;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class MonitorViewTests
{
    private static LogEntry E(BuildStatus st) => new() { Revision = "10", Version = "v1", Author = "ana", Status = st, Timestamp = new DateTime(2026, 12, 28, 9, 0, 0) };

    [Fact]
    public void Next_step_follows_close_then_copy_then_reprocess()
    {
        var closable = E(BuildStatus.Generated);
        closable.CanCloseLocal = true;
        Assert.Equal("Fechar", MonitorView.NextStep(closable));

        var ready = E(BuildStatus.Generated);
        ready.LocalState = FolderState.Closed;
        Assert.Equal("Copiar", MonitorView.NextStep(ready));

        Assert.Equal("Reprocessar", MonitorView.NextStep(E(BuildStatus.Error)));
        Assert.Equal("", MonitorView.NextStep(E(BuildStatus.Pending)));
        var gone = E(BuildStatus.Error);
        gone.Dismissed = true;
        Assert.Equal("", MonitorView.NextStep(gone));
    }

    [Fact]
    public void Entry_exposes_the_other_step_flag_for_the_extra_button()
    {
        var e = E(BuildStatus.Error);
        e.NextStep = "Reprocessar";
        Assert.True(e.HasOtherStep);
        e.NextStep = "Fechar";
        Assert.False(e.HasOtherStep);
        e.NextStep = "";
        Assert.False(e.HasOtherStep);
    }

    [Fact]
    public void Blocker_explains_what_is_missing()
    {
        Assert.Contains("disparo", MonitorView.Blocker(E(BuildStatus.Pending)));
        Assert.Contains("gerando", MonitorView.Blocker(E(BuildStatus.InProgress)));
        Assert.Contains("erro", MonitorView.Blocker(E(BuildStatus.Error)));
        var g = E(BuildStatus.Generated);
        g.CanCloseLocal = true; g.CanCloseCloud = true;
        Assert.Equal("Falta fechar as pastas Local e Cloud.", MonitorView.Blocker(g));
        g.CanCloseLocal = false;
        Assert.Equal("Falta fechar a pasta Cloud.", MonitorView.Blocker(g));
        var ready = E(BuildStatus.Generated);
        ready.LocalState = FolderState.Closed;
        Assert.Equal("Pronta para copiar para a rede.", MonitorView.Blocker(ready));
        ready.LocalDest = new DestinationInfo(DestLevel.Missing, "x", "");
        Assert.Contains("não foi encontrada", MonitorView.Blocker(ready));
    }

    [Fact]
    public void Timeline_lists_commit_generation_and_situation()
    {
        var e = E(BuildStatus.InProgress);
        e.StartedAt = new DateTime(2026, 12, 28, 9, 5, 0);
        e.BuildNumber = 42;
        var t = MonitorView.Timeline(e);
        Assert.Contains("r10 · v1 · ana", t);
        Assert.Contains("Commit: 28/12 09:00", t);
        Assert.Contains("(build #42)", t);
        Assert.Contains("Situação: O Jenkins está gerando", t);
    }

    [Fact]
    public void Scan_state_shows_last_next_and_waiting_time()
    {
        var now = new DateTime(2026, 12, 28, 14, 40, 0);
        Assert.Equal("Verificando o SVN agora…", MonitorView.ScanState(now, null, 60, running: true, monitors: true));
        Assert.StartsWith("Só acompanhando", MonitorView.ScanState(now, null, 60, false, monitors: false));
        Assert.Equal("Ainda não verificado nesta sessão", MonitorView.ScanState(now, null, 60, false, true));
        Assert.Equal("Verificado às 14:32 · próxima às 15:00 (em 20 min)", MonitorView.ScanState(now, new DateTime(2026, 12, 28, 14, 32, 0), 60, false, true));
    }

    [Fact]
    public void Count_and_new_window()
    {
        Assert.Equal("5 na lista", MonitorView.Count(5, 5));
        Assert.Equal("5 de 40", MonitorView.Count(5, 40));
        var now = new DateTime(2026, 12, 28, 10, 0, 0);
        Assert.True(MonitorView.IsNew(now.AddMinutes(-4), now));
        Assert.False(MonitorView.IsNew(now.AddMinutes(-6), now));
        Assert.False(MonitorView.IsNew(null, now));
    }

    [Fact]
    public void Pending_chip_counts_only_pending_rows()
    {
        var rows = new[] { E(BuildStatus.Pending), E(BuildStatus.Generated), E(BuildStatus.Pending) };
        Assert.Equal(2, ListFilter.Count(rows, ListChip.Pending));
        Assert.Equal("Pendentes", ListFilter.Label(ListChip.Pending));
    }
}
