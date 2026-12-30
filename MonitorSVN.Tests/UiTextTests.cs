using System.Collections.ObjectModel;
using MonitorSVN.Models;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class UiTextTests
{
    [Theory]
    [InlineData(true, false, true, true, "erro sem solução")]
    [InlineData(false, true, true, true, "busca")]
    [InlineData(false, false, false, false, "Configurações")]
    [InlineData(false, false, true, true, "outra data")]
    [InlineData(false, false, true, true, "Todos os dias")]
    [InlineData(false, false, true, false, "Forçar monitoramento")]
    public void Empty_list_explains_why_and_what_to_do(bool errors, bool search, bool configured, bool history, string expected) =>
        Assert.Contains(expected, UiText.EmptyList(errors, search, configured, history));

    [Fact]
    public void Diagnostic_text_appends_version_machine_and_time()
    {
        var t = UiText.Diagnostic("erro X\n", "1.0.5", "PC01", new DateTime(2026, 12, 24, 10, 30, 0));
        Assert.StartsWith("erro X", t);
        Assert.EndsWith("-- Monitor SVN v1.0.5 · PC01 · 24/12/2026 10:30", t);
    }

    [Fact]
    public async Task Cancelled_scan_stops_before_triggering_any_build()
    {
        var pending = new LogEntry { Revision = "1", Version = "379.48.2.30.74.9", Author = "ana", Timestamp = DateTime.Now, Status = BuildStatus.Pending };
        var entries = new ObservableCollection<LogEntry> { pending };
        var service = new MonitorService(entries);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.RunAsync(new AppSettings(), null, cts.Token));
        Assert.Equal(BuildStatus.Pending, pending.Status);   // nada foi disparado
        Assert.Null(pending.StartedAt);
    }
}
