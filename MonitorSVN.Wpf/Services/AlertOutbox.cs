using System.Net;
using System.Net.Http;
using System.Net.Mail;
using MonitorSVN.Models;

namespace MonitorSVN.Services;

public enum OutboxChannel { Email, Chat }

/// <summary>Um aviso ja montado, esperando para ser enviado (ou reenviado).</summary>
public sealed class OutboxItem
{
    public OutboxChannel Channel { get; init; }
    public string Subject { get; init; } = "";
    public string Text { get; init; } = "";
    public string? ThreadKey { get; init; }
    public DateTime Created { get; init; }
    public DateTime NextTry { get; set; }
    public int Attempts { get; set; }
}

/// <summary>
/// Fila de avisos por e-mail e Chat. As linhas sao marcadas como avisadas na hora, entao um envio que falha
/// (rede, SMTP fora, limite do Chat) nao pode se perder: o item volta para a fila e e tentado de novo com
/// intervalo crescente. Falha definitiva (configuracao ou endereco recusado) nao e repetida.
/// A fila fica so em memoria: fechar o app com envios pendentes os descarta.
/// </summary>
public sealed class AlertOutbox
{
    public const int MaxAttempts = 6;
    /// <summary>Conversa dos avisos do proprio monitor (ex.: varredura parada).</summary>
    public const string MonitorThread = "msvn-monitor";
    /// <summary>Conversa propria dos avisos de scripts DDL, separada dos de build e dos do monitor.</summary>
    public const string DdlThread = "msvn-ddl";
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(6);

    private readonly Func<OutboxItem, CancellationToken, Task> _send;
    private readonly List<OutboxItem> _items = new();
    private readonly object _gate = new();
    private int _flushing;

    /// <summary>Pausa depois de cada envio ao Chat (o espaco aceita cerca de 1 mensagem por segundo).</summary>
    public TimeSpan ChatGap { get; set; } = TimeSpan.FromMilliseconds(1100);

    public AlertOutbox(Func<OutboxItem, CancellationToken, Task> send) => _send = send;

    public int Count { get { lock (_gate) return _items.Count; } }

    public void Enqueue(OutboxChannel channel, string subject, string text, string? threadKey, DateTime now)
    {
        lock (_gate)
            _items.Add(new OutboxItem { Channel = channel, Subject = subject, Text = text, ThreadKey = threadKey, Created = now, NextTry = now });
    }

    /// <summary>Monta e enfileira os avisos de versoes nos canais ligados (e-mail: um so; Chat: uma conversa por versao).</summary>
    public void EnqueueAlerts(IReadOnlyList<BuildAlert> alerts, AppSettings settings, DateTime now)
    {
        if (alerts.Count == 0) return;
        if (settings.EmailEnabled)
        {
            var (subject, body) = EmailNotifier.Compose(alerts, settings, now);
            Enqueue(OutboxChannel.Email, subject, body, null, now);
        }
        if (settings.ChatEnabled)
            foreach (var (threadKey, message) in ChatNotifier.ComposeByVersion(alerts, settings, now))
                Enqueue(OutboxChannel.Chat, "", message, threadKey, now);
    }

    /// <summary>Aviso que nao e de uma versao (ex.: o proprio monitor parou de varrer). Vai pelos mesmos canais.</summary>
    /// <param name="chatThread">Conversa do Chat: avisos do mesmo assunto e do mesmo dia ficam juntos (o padrao e a do proprio monitor).</param>
    public void EnqueueNotice(string subject, string text, AppSettings settings, DateTime now, string chatThread = MonitorThread)
    {
        if (settings.EmailEnabled)
            Enqueue(OutboxChannel.Email, subject, text + Environment.NewLine + Environment.NewLine +
                $"Enviado pelo Monitor SVN v{AppInfo.Version} em {now:dd/MM/yyyy HH:mm} ({Environment.MachineName}).", null, now);
        if (settings.ChatEnabled)
            Enqueue(OutboxChannel.Chat, "", "*" + subject + "*" + Environment.NewLine + text, $"{chatThread}-{now:yyyy-MM-dd}", now);
    }

    /// <summary>Intervalo ate a proxima tentativa depois de <paramref name="attempts"/> falhas: 2, 4, 8, 16, 30 min.</summary>
    public static TimeSpan Backoff(int attempts) => TimeSpan.FromMinutes(Math.Min(30, 2 << Math.Max(0, attempts - 1)));

    /// <summary>Falha que repetir nao resolve: configuracao invalida, endereco recusado, webhook inexistente.</summary>
    public static bool IsPermanent(Exception ex) => ex switch
    {
        InvalidOperationException => true,
        HttpRequestException { StatusCode: { } code } =>
            (int)code is >= 400 and < 500 && code is not (HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests),
        SmtpException { StatusCode: var code } => (int)code >= 500,
        _ => false
    };

    /// <summary>Envia o que ja pode ser enviado. Devolve as mensagens dos itens que foram desistidos (para mostrar ao usuario).</summary>
    public async Task<List<string>> FlushAsync(DateTime now, CancellationToken ct = default)
    {
        var gaveUp = new List<string>();
        if (Interlocked.Exchange(ref _flushing, 1) == 1) return gaveUp;
        try
        {
            List<OutboxItem> due;
            lock (_gate) due = _items.Where(i => i.NextTry <= now).ToList();

            foreach (var item in due)
            {
                try
                {
                    await _send(item, ct);
                    lock (_gate) _items.Remove(item);
                    AppLog.Info($"Aviso enviado ({Name(item)})" + (item.Attempts > 0 ? $" na tentativa {item.Attempts + 1}." : "."));
                    if (item.Channel == OutboxChannel.Chat && ChatGap > TimeSpan.Zero) await Task.Delay(ChatGap, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    item.Attempts++;
                    var reason = ex.InnerException?.Message ?? ex.Message;
                    var permanent = IsPermanent(ex);
                    var tooOld = now - item.Created >= MaxAge;
                    if (permanent || item.Attempts >= MaxAttempts || tooOld)
                    {
                        lock (_gate) _items.Remove(item);
                        AppLog.Warn($"Aviso ({Name(item)}) descartado apos {item.Attempts} tentativa(s).", ex);
                        gaveUp.Add($"Não foi possível enviar o aviso ({Name(item)}): {reason}");
                    }
                    else
                    {
                        item.NextTry = now + Backoff(item.Attempts);
                        AppLog.Warn($"Aviso ({Name(item)}) falhou na tentativa {item.Attempts}; nova tentativa as {item.NextTry:HH:mm}.", ex);
                    }
                }
            }
        }
        finally { Volatile.Write(ref _flushing, 0); }
        return gaveUp;
    }

    private static string Name(OutboxItem i) => i.Channel == OutboxChannel.Email ? "e-mail" : "Google Chat";
}
