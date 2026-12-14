using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http;
using MonitorSVN.Models;
using MonitorSVN.Services;

namespace MonitorSVN.Tests;

/// <summary>Jenkins de mentira com respostas por trecho de caminho; o que nao estiver na tabela da 404.</summary>
internal sealed class ScriptedJenkins : HttpMessageHandler
{
    public Dictionary<string, string> Json { get; } = new();
    public string? Location { get; set; }
    public bool Down { get; set; }
    public List<string> Calls { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Calls.Add($"{request.Method} {request.RequestUri!.AbsolutePath}");
        if (Down) throw new HttpRequestException("sem conexao");
        var path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Post && !path.EndsWith("/api/json"))
        {
            var ok = new HttpResponseMessage(HttpStatusCode.Created);
            if (Location is not null) ok.Headers.Location = new Uri(Location);
            return Task.FromResult(ok);
        }
        foreach (var (part, body) in Json)
            if (path.Contains(part)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}

public class JenkinsStateTests
{
    private const string Version = "379.48.2.30.74.150";
    private static JenkinsClient Client(ScriptedJenkins h) => new("http://jenkins.test/", "", "", h);

    private static LogEntry Running(string rev = "10") => new()
    {
        Revision = rev, Author = "ana", Version = Version, Timestamp = DateTime.Now,
        Status = BuildStatus.InProgress, StartedAt = DateTime.Now, QueueItemId = 77
    };

    // ------------------------------------------------------------------ cliente

    [Fact]
    public async Task Trigger_returns_the_queue_item_from_the_Location_header()
    {
        var h = new ScriptedJenkins { Location = "http://jenkins.test/queue/item/4321/" };
        using var jenkins = Client(h);
        Assert.Equal(4321L, await jenkins.TriggerBuildAsync("http://jenkins.test/job/%token%/build", Version, CancellationToken.None));
    }

    [Fact]
    public async Task Trigger_returns_null_when_Jenkins_gives_no_Location()
    {
        using var jenkins = Client(new ScriptedJenkins());
        Assert.Null(await jenkins.TriggerBuildAsync("http://jenkins.test/job/%token%/build", Version, CancellationToken.None));
    }

    [Fact]
    public async Task State_is_queued_with_the_reason_while_the_item_waits()
    {
        var h = new ScriptedJenkins();
        h.Json["/queue/item/77/"] = "{\"why\":\"Aguardando agente\"}";
        using var jenkins = Client(h);

        var s = await jenkins.GetBuildStateAsync(Version, 77, null, CancellationToken.None);

        Assert.Equal(JenkinsPhase.Queued, s.Phase);
        Assert.Equal("Aguardando agente", s.Why);
    }

    [Fact]
    public async Task State_is_cancelled_when_the_queue_item_was_cancelled()
    {
        var h = new ScriptedJenkins();
        h.Json["/queue/item/77/"] = "{\"cancelled\":true}";
        using var jenkins = Client(h);
        Assert.Equal(JenkinsPhase.Cancelled, (await jenkins.GetBuildStateAsync(Version, 77, null, CancellationToken.None)).Phase);
    }

    [Fact]
    public async Task State_finds_the_build_number_and_its_result()
    {
        var h = new ScriptedJenkins();
        h.Json["/queue/item/77/"] = "{\"executable\":{\"number\":12}}";
        h.Json[$"/job/{Version}/12/"] = "{\"building\":false,\"result\":\"FAILURE\"}";
        using var jenkins = Client(h);

        var s = await jenkins.GetBuildStateAsync(Version, 77, null, CancellationToken.None);

        Assert.Equal(JenkinsPhase.Finished, s.Phase);
        Assert.Equal(12, s.Number);
        Assert.Equal("FAILURE", s.Result);
    }

    [Fact]
    public async Task State_is_running_while_the_build_is_building()
    {
        var h = new ScriptedJenkins();
        h.Json[$"/job/{Version}/12/"] = "{\"building\":true,\"result\":null}";
        using var jenkins = Client(h);
        var s = await jenkins.GetBuildStateAsync(Version, 77, 12, CancellationToken.None);
        Assert.Equal(JenkinsPhase.Running, s.Phase);
        Assert.DoesNotContain(h.Calls, c => c.Contains("/queue/"));   // numero conhecido: nao volta a fila
    }

    [Fact]
    public async Task State_is_unknown_when_the_queue_item_has_expired_and_the_number_was_never_seen()
    {
        using var jenkins = Client(new ScriptedJenkins());
        Assert.Equal(JenkinsPhase.Unknown, (await jenkins.GetBuildStateAsync(Version, 77, null, CancellationToken.None)).Phase);
    }

    [Fact]
    public void BuildUrl_points_to_the_exact_build_when_the_number_is_known()
    {
        Assert.Equal($"http://j/job/{Version}/12/", JenkinsClient.BuildUrl("http://j", Version, 12)?.AbsoluteUri);
        Assert.Equal($"http://j/job/{Version}/", JenkinsClient.BuildUrl("http://j", Version, null)?.AbsoluteUri);
    }

    // ------------------------------------------------------------------ regras do servico

    [Fact]
    public void A_failed_build_without_error_file_becomes_Error_only_on_the_second_consecutive_look()
    {
        var entry = Running();
        var service = new MonitorService(new ObservableCollection<LogEntry> { entry });
        var finished = new JenkinsBuildState(JenkinsPhase.Finished, 12, "FAILURE");

        Assert.False(service.ApplyJenkinsState(entry, finished, new AppSettings()));
        Assert.Equal(BuildStatus.InProgress, entry.Status);
        Assert.Equal(12, entry.BuildNumber);

        Assert.True(service.ApplyJenkinsState(entry, finished, new AppSettings()));
        Assert.Equal(BuildStatus.Error, entry.Status);
        Assert.Contains("FAILURE", entry.ErrorDetail);
        Assert.NotNull(entry.FinishedAt);
    }

    [Fact]
    public void A_build_that_started_running_again_resets_the_wait()
    {
        var entry = Running();
        var service = new MonitorService(new ObservableCollection<LogEntry> { entry });
        var settings = new AppSettings();

        service.ApplyJenkinsState(entry, new(JenkinsPhase.Finished, 12, "FAILURE"), settings);
        service.ApplyJenkinsState(entry, new(JenkinsPhase.Running, 13), settings);   // novo build da mesma linha
        Assert.False(service.ApplyJenkinsState(entry, new(JenkinsPhase.Finished, 13, "FAILURE"), settings));
        Assert.Equal(BuildStatus.InProgress, entry.Status);
    }

    [Fact]
    public void A_successful_build_without_done_file_stays_in_progress_with_an_explanation()
    {
        var entry = Running();
        var service = new MonitorService(new ObservableCollection<LogEntry> { entry });
        var ok = new JenkinsBuildState(JenkinsPhase.Finished, 12, "SUCCESS");

        service.ApplyJenkinsState(entry, ok, new AppSettings());
        Assert.False(service.ApplyJenkinsState(entry, ok, new AppSettings()));

        Assert.Equal(BuildStatus.InProgress, entry.Status);
        Assert.Contains("concluido.txt", entry.ErrorDetail);
    }

    [Fact]
    public void A_cancelled_queue_item_becomes_Error_at_once()
    {
        var entry = Running();
        var service = new MonitorService(new ObservableCollection<LogEntry> { entry });

        Assert.True(service.ApplyJenkinsState(entry, new(JenkinsPhase.Cancelled), new AppSettings()));
        Assert.Equal(BuildStatus.Error, entry.Status);
    }

    [Fact]
    public void Queue_reason_is_shown_while_waiting_and_cleared_when_the_build_starts()
    {
        var entry = Running();
        var service = new MonitorService(new ObservableCollection<LogEntry> { entry });

        service.ApplyJenkinsState(entry, new(JenkinsPhase.Queued, Why: "Aguardando agente"), new AppSettings());
        Assert.Contains("Aguardando agente", entry.ErrorDetail);

        service.ApplyJenkinsState(entry, new(JenkinsPhase.Running, 12), new AppSettings());
        Assert.Null(entry.ErrorDetail);
        Assert.Equal(BuildStatus.InProgress, entry.Status);
    }

    [Fact]
    public async Task RefreshJenkins_asks_Jenkins_only_about_lines_with_a_known_queue_item_or_build()
    {
        var withId = Running("10");
        var legacy = Running("11"); legacy.QueueItemId = null;
        var h = new ScriptedJenkins();
        h.Json["/queue/item/77/"] = "{\"cancelled\":true}";
        var service = new MonitorService(new ObservableCollection<LogEntry> { withId, legacy }, () => Client(h));

        Assert.True(await service.RefreshJenkinsAsync(new AppSettings(), CancellationToken.None));

        Assert.Equal(BuildStatus.Error, withId.Status);
        Assert.Equal(BuildStatus.InProgress, legacy.Status);
        Assert.Single(h.Calls);
    }

    // ------------------------------------------------------------------ Jenkins fora do ar

    [Fact]
    public async Task When_Jenkins_is_unreachable_the_first_failure_postpones_the_rest()
    {
        var root = Path.Combine(Path.GetTempPath(), "msvn-down-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var entries = new ObservableCollection<LogEntry>();
            foreach (var (rev, version) in new[] { ("1", "379.1"), ("2", "379.2"), ("3", "379.3") })
                entries.Add(new LogEntry { Revision = rev, Author = "ana", Version = version, Timestamp = DateTime.Now, Status = BuildStatus.Pending });
            var h = new ScriptedJenkins { Down = true };
            var service = new MonitorService(entries, () => Client(h));
            var settings = new AppSettings { GenerationRoot = root, BuildUrlTemplate = "http://jenkins.test/job/%token%/build" };

            var messages = await service.TriggerPendingAsync(settings, null, CancellationToken.None);

            Assert.All(entries, e => Assert.Equal(BuildStatus.Pending, e.Status));
            Assert.Equal(1, h.Calls.Count(c => c.StartsWith("GET")) );   // so a primeira versao chegou a tentar
            Assert.Contains(messages, m => m.Contains("2 disparo(s) adiado(s)"));
        }
        finally { Directory.Delete(root, true); }
    }
}
