using System.Collections.ObjectModel;
using System.Net;
using System.Net.Http;
using MonitorSVN.Models;
using MonitorSVN.Services;

namespace MonitorSVN.Tests;

/// <summary>Jenkins de mentira com console, crumb que gira e build que termina.</summary>
internal sealed class SimJenkins : HttpMessageHandler
{
    public List<string> Calls { get; } = new();
    public string Console { get; set; } = "";
    public string BuildJson { get; set; } = "{\"building\":false,\"result\":\"FAILURE\"}";
    public string IssuedCrumb { get; set; } = "c1";
    public string ValidCrumb { get; set; } = "c1";
    public bool UseCrumb { get; set; }
    public bool ConsoleFails { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.AbsolutePath;
        var query = request.RequestUri.Query;
        Calls.Add($"{request.Method} {path}{query}");
        HttpResponseMessage Ok(string body = "{}") => new(HttpStatusCode.OK) { Content = new StringContent(body) };

        if (path.EndsWith("crumbIssuer/api/json"))
            return Task.FromResult(UseCrumb
                ? Ok($"{{\"crumbRequestField\":\"Jenkins-Crumb\",\"crumb\":\"{IssuedCrumb}\"}}")
                : new HttpResponseMessage(HttpStatusCode.NotFound));

        if (request.Method == HttpMethod.Post)
        {
            if (UseCrumb && !(request.Headers.TryGetValues("Jenkins-Crumb", out var v) && v.First() == ValidCrumb))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created));
        }

        if (path.EndsWith("/logText/progressiveText"))
        {
            if (ConsoleFails) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            var bytes = System.Text.Encoding.UTF8.GetBytes(Console);
            var start = long.Parse(System.Web.HttpUtility.ParseQueryString(query)["start"]!);
            var body = start >= bytes.Length ? "" : System.Text.Encoding.UTF8.GetString(bytes[(int)start..]);
            var response = Ok(body);
            response.Headers.Add("X-Text-Size", bytes.Length.ToString());
            return Task.FromResult(response);
        }
        if (path.Contains("/queue/item/")) return Task.FromResult(Ok("{\"executable\":{\"number\":12}}"));
        if (path.EndsWith("/api/json")) return Task.FromResult(Ok(BuildJson));
        return Task.FromResult(Ok());
    }
}

public class JenkinsConsoleTests
{
    private const string Version = "379.48.2.30.74.150";
    private static JenkinsClient Client(SimJenkins h) => new("http://jenkins.test/", "", "", h);

    // ------------------------------------------------------------------ motivo a partir do console

    [Fact]
    public void The_first_Fatal_line_is_the_reason()
    {
        var console = "Compiling...\r\nFatal: F2613 Unit 'untX' not found.\r\nFatal: F1026 outro\r\nFinished: FAILURE\r\n";
        Assert.Equal("Fatal: F2613 Unit 'untX' not found.", JenkinsClient.ErrorFromConsole(console));
    }

    [Fact]
    public void Without_Fatal_the_last_error_line_is_used_and_Finished_is_ignored()
    {
        var console = "step 1\nERROR: could not copy file\nstep 3 ok\nERROR: build step failed\nFinished: FAILURE\n";
        Assert.Equal("ERROR: build step failed", JenkinsClient.ErrorFromConsole(console));
    }

    [Fact]
    public void Without_any_error_text_the_last_lines_are_used()
    {
        Assert.Equal("linha dois linha tres", JenkinsClient.ErrorFromConsole("linha um\nlinha dois\nlinha tres\nFinished: ABORTED\n"));
        Assert.Equal("", JenkinsClient.ErrorFromConsole(null));
        Assert.Equal("", JenkinsClient.ErrorFromConsole("Finished: FAILURE"));
    }

    [Fact]
    public void A_long_reason_is_cut_to_200_characters()
    {
        Assert.True(JenkinsClient.ErrorFromConsole("Fatal: " + new string('x', 500)).Length <= 201);
    }

    [Fact]
    public async Task Console_tail_reads_only_the_end_of_a_big_log()
    {
        var h = new SimJenkins { Console = new string('a', 40000) + "FIM" };
        using var jenkins = Client(h);

        var tail = await jenkins.GetConsoleTailAsync(Version, 12, CancellationToken.None);

        Assert.NotNull(tail);
        Assert.True(tail!.Length <= 16100, $"trouxe {tail.Length} caracteres");
        Assert.EndsWith("FIM", tail);
        Assert.Equal(2, h.Calls.Count(c => c.Contains("progressiveText")));   // 1 para o tamanho, 1 para o fim
    }

    [Fact]
    public async Task Console_tail_is_null_when_Jenkins_refuses()
    {
        using var jenkins = Client(new SimJenkins { ConsoleFails = true });
        Assert.Null(await jenkins.GetConsoleTailAsync(Version, 12, CancellationToken.None));
    }

    // ------------------------------------------------------------------ Erro com o motivo

    [Fact]
    public async Task A_failed_build_without_error_file_gets_the_console_reason_and_a_suspect_can_be_found()
    {
        var h = new SimJenkins { Console = "Compiling\r\nFatal: F2613 Unit 'untGarantia' not found.\r\nFinished: FAILURE\r\n" };
        var entry = new LogEntry
        {
            Revision = "10", Author = "ana", Version = Version, Timestamp = DateTime.Now,
            Status = BuildStatus.InProgress, StartedAt = DateTime.Now, QueueItemId = 77
        };
        var service = new MonitorService(new ObservableCollection<LogEntry> { entry }, () => Client(h));
        var settings = new AppSettings();

        Assert.False(await service.RefreshJenkinsAsync(settings, CancellationToken.None));   // 1a vez: espera o arquivo
        Assert.DoesNotContain(h.Calls, c => c.Contains("progressiveText"));                  // e nao gasta chamada no console

        Assert.True(await service.RefreshJenkinsAsync(settings, CancellationToken.None));

        Assert.Equal(BuildStatus.Error, entry.Status);
        Assert.Contains("FAILURE", entry.ErrorDetail);
        Assert.Contains("Fatal: F2613 Unit 'untGarantia' not found.", entry.ErrorDetail);
        Assert.Equal("untGarantia.pas", ErrorBlame.ExtractFile(entry.ErrorDetail));
    }

    [Fact]
    public async Task If_the_console_cannot_be_read_the_error_still_happens_without_the_reason()
    {
        var h = new SimJenkins { ConsoleFails = true };
        var entry = new LogEntry
        {
            Revision = "10", Author = "ana", Version = Version, Timestamp = DateTime.Now,
            Status = BuildStatus.InProgress, StartedAt = DateTime.Now, QueueItemId = 77
        };
        var service = new MonitorService(new ObservableCollection<LogEntry> { entry }, () => Client(h));

        await service.RefreshJenkinsAsync(new AppSettings(), CancellationToken.None);
        await service.RefreshJenkinsAsync(new AppSettings(), CancellationToken.None);

        Assert.Equal(BuildStatus.Error, entry.Status);
        Assert.EndsWith("(sem erro.txt).", entry.ErrorDetail);
    }

    // ------------------------------------------------------------------ crumb guardado

    [Fact]
    public async Task The_crumb_is_fetched_once_for_several_posts()
    {
        var h = new SimJenkins { UseCrumb = true };
        using var jenkins = Client(h);

        for (var i = 0; i < 3; i++)
            await jenkins.TriggerBuildAsync("http://jenkins.test/job/%token%/build", Version, CancellationToken.None);

        Assert.Equal(1, h.Calls.Count(c => c.Contains("crumbIssuer")));
        Assert.Equal(3, h.Calls.Count(c => c.StartsWith("POST")));
    }

    [Fact]
    public async Task A_rejected_cached_crumb_is_renewed_and_the_call_repeated_once()
    {
        var h = new SimJenkins { UseCrumb = true };
        using var jenkins = Client(h);
        await jenkins.TriggerBuildAsync("http://jenkins.test/job/%token%/build", Version, CancellationToken.None);

        h.IssuedCrumb = h.ValidCrumb = "c2";   // o Jenkins girou o crumb (reinicio, sessao nova)
        await jenkins.TriggerBuildAsync("http://jenkins.test/job/%token%/build", Version, CancellationToken.None);

        Assert.Equal(2, h.Calls.Count(c => c.Contains("crumbIssuer")));
        Assert.Equal(3, h.Calls.Count(c => c.StartsWith("POST")));   // 1 ok + 1 recusado + 1 repetido
    }

    [Fact]
    public async Task A_fresh_crumb_that_is_rejected_is_not_retried_forever()
    {
        var h = new SimJenkins { UseCrumb = true, ValidCrumb = "outro" };
        using var jenkins = Client(h);

        await Assert.ThrowsAsync<HttpRequestException>(() =>
            jenkins.TriggerBuildAsync("http://jenkins.test/job/%token%/build", Version, CancellationToken.None));

        Assert.Equal(1, h.Calls.Count(c => c.StartsWith("POST")));
    }
}
