using System.Net;
using System.Net.Http;
using MonitorSVN.Models;
using MonitorSVN.Services;

namespace MonitorSVN.Tests;

public class AlertOutboxTests
{
    private static readonly DateTime T0 = new(2026, 12, 14, 10, 0, 0);

    private static AlertOutbox Outbox(Func<OutboxItem, Task> send) =>
        new((item, _) => send(item)) { ChatGap = TimeSpan.Zero };

    [Fact]
    public async Task A_successful_send_empties_the_queue()
    {
        var sent = new List<string>();
        var box = Outbox(i => { sent.Add(i.Text); return Task.CompletedTask; });
        box.Enqueue(OutboxChannel.Email, "assunto", "corpo", null, T0);

        var gaveUp = await box.FlushAsync(T0);

        Assert.Empty(gaveUp);
        Assert.Equal(0, box.Count);
        Assert.Equal(new[] { "corpo" }, sent);
    }

    [Fact]
    public async Task A_failed_send_stays_queued_and_is_retried_only_after_the_backoff()
    {
        var calls = 0;
        var box = Outbox(_ => ++calls == 1 ? Task.FromException(new HttpRequestException("sem rede")) : Task.CompletedTask);
        box.Enqueue(OutboxChannel.Chat, "", "msg", "msvn-1", T0);

        Assert.Empty(await box.FlushAsync(T0));
        Assert.Equal(1, box.Count);

        await box.FlushAsync(T0.AddMinutes(1));        // cedo demais: nao tenta
        Assert.Equal(1, calls);

        await box.FlushAsync(T0.AddMinutes(3));        // passou dos 2 min
        Assert.Equal(2, calls);
        Assert.Equal(0, box.Count);
    }

    [Fact]
    public async Task After_the_attempt_limit_the_item_is_dropped_with_a_message()
    {
        var box = Outbox(_ => Task.FromException(new HttpRequestException("servidor fora")));
        box.Enqueue(OutboxChannel.Email, "a", "b", null, T0);

        var now = T0;
        var gaveUp = new List<string>();
        for (var i = 0; i < AlertOutbox.MaxAttempts; i++, now = now.AddHours(1))   // sempre depois do backoff
            gaveUp.AddRange(await box.FlushAsync(now));

        Assert.Equal(0, box.Count);
        var message = Assert.Single(gaveUp);
        Assert.Contains("e-mail", message);
        Assert.Contains("servidor fora", message);
    }

    [Fact]
    public async Task An_item_older_than_the_max_age_is_dropped_on_its_next_failure()
    {
        var box = Outbox(_ => Task.FromException(new HttpRequestException("x")));
        box.Enqueue(OutboxChannel.Chat, "", "m", null, T0);

        var gaveUp = await box.FlushAsync(T0 + AlertOutbox.MaxAge);

        Assert.Single(gaveUp);
        Assert.Equal(0, box.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.Forbidden, true)]
    [InlineData(HttpStatusCode.TooManyRequests, false)]
    [InlineData(HttpStatusCode.RequestTimeout, false)]
    [InlineData(HttpStatusCode.BadGateway, false)]
    public void Http_rejections_are_permanent_only_when_repeating_cannot_help(HttpStatusCode code, bool permanent)
    {
        Assert.Equal(permanent, AlertOutbox.IsPermanent(new HttpRequestException("x", null, code)));
    }

    [Fact]
    public void Connection_failures_and_invalid_settings_are_classified()
    {
        Assert.False(AlertOutbox.IsPermanent(new HttpRequestException("sem conexao")));
        Assert.False(AlertOutbox.IsPermanent(new TaskCanceledException()));
        Assert.True(AlertOutbox.IsPermanent(new InvalidOperationException("Informe o servidor SMTP.")));
        Assert.True(AlertOutbox.IsPermanent(new System.Net.Mail.SmtpException(System.Net.Mail.SmtpStatusCode.MailboxUnavailable)));
        Assert.False(AlertOutbox.IsPermanent(new System.Net.Mail.SmtpException(System.Net.Mail.SmtpStatusCode.ServiceNotAvailable)));
    }

    [Fact]
    public async Task A_permanent_failure_is_not_retried()
    {
        var calls = 0;
        var box = Outbox(_ => { calls++; return Task.FromException(new InvalidOperationException("Informe o servidor SMTP.")); });
        box.Enqueue(OutboxChannel.Email, "a", "b", null, T0);

        var gaveUp = await box.FlushAsync(T0);

        Assert.Single(gaveUp);
        Assert.Equal(0, box.Count);
        await box.FlushAsync(T0.AddDays(1));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Backoff_grows_and_is_capped_at_thirty_minutes()
    {
        Assert.Equal(TimeSpan.FromMinutes(2), AlertOutbox.Backoff(1));
        Assert.Equal(TimeSpan.FromMinutes(4), AlertOutbox.Backoff(2));
        Assert.Equal(TimeSpan.FromMinutes(16), AlertOutbox.Backoff(4));
        Assert.Equal(TimeSpan.FromMinutes(30), AlertOutbox.Backoff(5));
        Assert.Equal(TimeSpan.FromMinutes(30), AlertOutbox.Backoff(20));
    }

    // ------------------------------------------------------------------ Chat por conversa

    private static BuildAlert Alert(string version, AlertKind kind) => new(kind,
        new LogEntry { Version = version, Revision = "1", Author = "bia", Status = BuildStatus.Error, FinishedAt = T0, StartedAt = T0 }, "");

    [Fact]
    public void Chat_gets_one_message_per_version_with_that_versions_thread_key()
    {
        var alerts = new List<BuildAlert> { Alert("v1", AlertKind.Error), Alert("v2", AlertKind.Error), Alert("v1", AlertKind.Slow) };

        var messages = ChatNotifier.ComposeByVersion(alerts, new AppSettings(), T0);

        Assert.Equal(new[] { "msvn-v1", "msvn-v2" }, messages.Select(m => m.ThreadKey));
        Assert.Equal(2, messages[0].Text.Split('•').Length - 1);   // as duas linhas de v1 juntas
        Assert.DoesNotContain("v2", messages[0].Text);
    }

    [Fact]
    public void Webhook_url_gets_the_thread_key_without_breaking_the_existing_query()
    {
        var url = ChatNotifier.WithThread("https://chat.googleapis.com/v1/spaces/AAA/messages?key=K&token=T", "msvn-1.2");

        Assert.StartsWith("https://chat.googleapis.com/v1/spaces/AAA/messages?key=K&token=T&threadKey=msvn-1.2&", url);
        Assert.Contains("messageReplyOption=REPLY_MESSAGE_FALLBACK_TO_NEW_THREAD", url);
        Assert.Equal("https://chat.googleapis.com/x?k=1", ChatNotifier.WithThread(" https://chat.googleapis.com/x?k=1 ", null));
    }
}
