using System.Collections.ObjectModel;
using MonitorSVN.Models;
using MonitorSVN.Services;

namespace MonitorSVN.Tests;

public class ScanScheduleTests
{
    private static DateTime At(int h, int m, int day = 14) => new(2026, 12, day, h, m, 0);   // 14/12/2026 e segunda

    // ------------------------------------------------------------------ agenda

    [Fact]
    public void Hourly_schedule_keeps_the_top_of_the_hour_behaviour()
    {
        Assert.False(ScanSchedule.IsDue(At(14, 59), At(14, 5), 60));
        Assert.True(ScanSchedule.IsDue(At(15, 0), At(14, 5), 60));
        Assert.Equal(At(15, 0), ScanSchedule.Next(At(14, 5), 60));
    }

    [Fact]
    public void Shorter_intervals_are_aligned_to_the_clock()
    {
        Assert.False(ScanSchedule.IsDue(At(14, 14), At(14, 2), 15));
        Assert.True(ScanSchedule.IsDue(At(14, 15), At(14, 2), 15));
        Assert.Equal(At(14, 15), ScanSchedule.Next(At(14, 2), 15));
        Assert.Equal(At(14, 30), ScanSchedule.Next(At(14, 15), 15));
    }

    [Fact]
    public void A_scan_that_ran_late_does_not_make_the_next_one_run_early_or_twice()
    {
        // varredura de 14:00 que terminou 14:17: a faixa 14:15 ja foi coberta, a proxima e 14:30
        Assert.False(ScanSchedule.IsDue(At(14, 20), At(14, 17), 15));
        Assert.True(ScanSchedule.IsDue(At(14, 30), At(14, 17), 15));
    }

    [Fact]
    public void First_run_and_a_new_day_are_always_due()
    {
        Assert.True(ScanSchedule.IsDue(At(8, 0), null, 60));
        Assert.True(ScanSchedule.IsDue(At(0, 1, 15), At(23, 59), 60));
    }

    [Fact]
    public void Next_rolls_to_midnight_when_the_slot_does_not_fit_in_the_day()
    {
        Assert.Equal(At(0, 0, 15), ScanSchedule.Next(At(23, 40), 45));
        Assert.Equal(At(0, 0, 15), ScanSchedule.Next(At(23, 30), 60));
    }

    [Fact]
    public void A_clock_that_went_back_is_not_due()
    {
        Assert.False(ScanSchedule.IsDue(At(10, 0), At(11, 0), 60));
    }

    // ------------------------------------------------------------------ vigia

    [Fact]
    public void Threshold_is_two_hours_or_two_intervals_when_larger()
    {
        Assert.Equal(TimeSpan.FromHours(2), ScanWatchdog.Threshold(60));
        Assert.Equal(TimeSpan.FromHours(2), ScanWatchdog.Threshold(15));
        Assert.Equal(TimeSpan.FromMinutes(160), ScanWatchdog.Threshold(80));
    }

    [Fact]
    public void Watchdog_only_speaks_during_business_hours()
    {
        var last = At(8, 0);
        Assert.True(ScanWatchdog.IsStale(At(10, 30), last, At(7, 0), 60));
        Assert.False(ScanWatchdog.IsStale(At(10, 30, 13), last.AddDays(-1), At(7, 0, 13), 60), "domingo");
        Assert.False(ScanWatchdog.IsStale(At(22, 0), At(8, 0), At(7, 0), 60), "fora do expediente");
        Assert.False(ScanWatchdog.IsStale(At(9, 30), last, At(7, 0), 60), "ainda dentro do limite");
    }

    [Fact]
    public void Opening_the_app_after_a_weekend_does_not_alert_at_once()
    {
        var fridayScan = At(18, 0, 11);
        var openedMonday = At(7, 30);

        Assert.False(ScanWatchdog.IsStale(At(7, 31), fridayScan, openedMonday, 60));
        Assert.Equal(openedMonday, ScanWatchdog.Reference(fridayScan, openedMonday));
        // mas se a primeira varredura do dia falha, avisa depois de 2 h
        Assert.True(ScanWatchdog.IsStale(At(9, 31), fridayScan, openedMonday, 60));
    }

    [Fact]
    public void A_new_full_scan_moves_the_reference_forward()
    {
        Assert.Equal(At(10, 0), ScanWatchdog.Reference(At(10, 0), At(7, 0)));
        Assert.Contains("há 2 h", ScanWatchdog.Message(At(12, 0), At(10, 0)));
    }

    // ------------------------------------------------------------------ pendentes de um Jenkins que voltou

    [Fact]
    public async Task After_a_failed_trigger_pending_lines_wait_a_growing_time_before_the_next_try()
    {
        var root = Path.Combine(Path.GetTempPath(), "msvn-retry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var entry = new LogEntry { Revision = "1", Author = "ana", Version = "379.1", Timestamp = DateTime.Now, Status = BuildStatus.Pending };
            var down = new ScriptedJenkins { Down = true };
            var settings = new AppSettings { GenerationRoot = root, BuildUrlTemplate = "http://jenkins.test/job/%token%/build" };
            var service = new MonitorService(new ObservableCollection<LogEntry> { entry }, () => new JenkinsClient("http://jenkins.test/", "", "", down));

            Assert.True(service.CanRetryPending(DateTime.Now));                 // nunca falhou
            await service.TriggerPendingAsync(settings, null, CancellationToken.None);

            Assert.False(service.CanRetryPending(DateTime.Now));                // acabou de falhar
            Assert.True(service.CanRetryPending(DateTime.Now.AddMinutes(3)));   // 1a espera: 2 min
            await service.TriggerPendingAsync(settings, null, CancellationToken.None);
            Assert.False(service.CanRetryPending(DateTime.Now.AddMinutes(3)));  // 2a espera: 4 min
            Assert.True(service.CanRetryPending(DateTime.Now.AddMinutes(5)));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task A_successful_trigger_clears_the_wait_and_without_pending_there_is_nothing_to_retry()
    {
        var root = Path.Combine(Path.GetTempPath(), "msvn-retry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "379.1"));
        try
        {
            var entry = new LogEntry { Revision = "1", Author = "ana", Version = "379.1", Timestamp = DateTime.Now, Status = BuildStatus.Pending };
            var down = new ScriptedJenkins { Down = true };
            var fake = new FakeJenkins();
            var useDown = true;
            var settings = new AppSettings { GenerationRoot = root, BuildUrlTemplate = "http://jenkins.test/job/%token%/build?token=%token%" };
            var service = new MonitorService(new ObservableCollection<LogEntry> { entry },
                () => useDown ? new JenkinsClient("http://jenkins.test/", "", "", down) : new JenkinsClient("http://jenkins.test/", "", "", fake));

            await service.TriggerPendingAsync(settings, null, CancellationToken.None);   // falha
            useDown = false;
            var messages = await service.TriggerPendingAsync(settings, null, CancellationToken.None);   // Jenkins voltou

            Assert.Empty(messages);
            Assert.Equal(BuildStatus.InProgress, entry.Status);
            Assert.False(service.CanRetryPending(DateTime.Now));   // nada pendente
        }
        finally { Directory.Delete(root, true); }
    }

    // ------------------------------------------------------------------ fila de avisos

    [Fact]
    public void Notices_go_to_the_enabled_channels_only()
    {
        var box = new AlertOutbox((_, _) => Task.CompletedTask);
        var onlyChat = new AppSettings { ChatEnabled = true };
        var both = new AppSettings { ChatEnabled = true, EmailEnabled = true };

        box.EnqueueNotice("assunto", "texto", new AppSettings(), At(10, 0));
        Assert.Equal(0, box.Count);
        box.EnqueueNotice("assunto", "texto", onlyChat, At(10, 0));
        Assert.Equal(1, box.Count);
        box.EnqueueNotice("assunto", "texto", both, At(10, 0));
        Assert.Equal(3, box.Count);
    }

    [Fact]
    public async Task Ddl_notices_use_their_own_chat_thread_and_monitor_notices_keep_theirs()
    {
        var sent = new List<OutboxItem>();
        var box = new AlertOutbox((i, _) => { sent.Add(i); return Task.CompletedTask; }) { ChatGap = TimeSpan.Zero };
        var settings = new AppSettings { ChatEnabled = true };
        box.EnqueueNotice("DDL", "texto", settings, At(10, 0), AlertOutbox.DdlThread);
        box.EnqueueNotice("Varredura parada", "texto", settings, At(10, 0));
        await box.FlushAsync(At(10, 0));
        Assert.Equal([$"msvn-ddl-{At(10, 0):yyyy-MM-dd}", $"msvn-monitor-{At(10, 0):yyyy-MM-dd}"], sent.Select(i => i.ThreadKey));
    }

    [Fact]
    public async Task Each_day_opens_a_new_chat_thread_for_notices()
    {
        var sent = new List<OutboxItem>();
        var box = new AlertOutbox((i, _) => { sent.Add(i); return Task.CompletedTask; }) { ChatGap = TimeSpan.Zero };
        var settings = new AppSettings { ChatEnabled = true };
        var first = new DateTime(2026, 12, 24, 10, 26, 0);
        box.EnqueueNotice("DDL", "a", settings, first, AlertOutbox.DdlThread);
        box.EnqueueNotice("DDL", "b", settings, first.AddHours(8), AlertOutbox.DdlThread);   // mesmo dia: mesma conversa
        box.EnqueueNotice("DDL", "c", settings, first.AddDays(7), AlertOutbox.DdlThread);    // outro dia: conversa nova
        await box.FlushAsync(first.AddDays(7));
        Assert.Equal(["msvn-ddl-2026-12-24", "msvn-ddl-2026-12-24", "msvn-ddl-2026-12-31"], sent.Select(i => i.ThreadKey));
    }

    [Fact]
    public async Task EnqueueAlerts_sends_one_email_and_one_chat_message_per_version()
    {
        var sent = new List<OutboxItem>();
        var box = new AlertOutbox((i, _) => { sent.Add(i); return Task.CompletedTask; }) { ChatGap = TimeSpan.Zero };
        var settings = new AppSettings { ChatEnabled = true, EmailEnabled = true };
        BuildAlert A(string v) => new(AlertKind.Error, new LogEntry { Version = v, Revision = "1", Author = "bia", Status = BuildStatus.Error, FinishedAt = At(10, 0) }, "");

        box.EnqueueAlerts(new[] { A("v1"), A("v2") }, settings, At(10, 0));
        await box.FlushAsync(At(10, 0));

        Assert.Equal(1, sent.Count(i => i.Channel == OutboxChannel.Email));
        Assert.Equal(2, sent.Count(i => i.Channel == OutboxChannel.Chat));
    }
}
