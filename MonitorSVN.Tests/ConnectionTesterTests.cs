using System.Net;
using System.Net.Http;
using MonitorSVN.Models;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class ConnectionTesterTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> f) : HttpMessageHandler
    {
        public HttpRequestMessage? Last { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Last = request;
            return Task.FromResult(f(request));
        }
    }

    private static AppSettings S(string url = "https://jenkins.local", string user = "ana", string pwd = "tok") =>
        new() { JenkinsUrl = url, JenkinsUser = user, Password = pwd };

    [Fact]
    public async Task Jenkins_ok_sends_basic_auth_to_the_api_root()
    {
        var h = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var r = await ConnectionTester.TestJenkinsAsync(S(), default, h);
        Assert.True(r.Ok);
        Assert.Equal("/api/json", h.Last!.RequestUri!.AbsolutePath);
        Assert.Equal("Basic", h.Last.Headers.Authorization!.Scheme);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "recusou")]
    [InlineData(HttpStatusCode.Forbidden, "recusou")]
    [InlineData(HttpStatusCode.NotFound, "404")]
    [InlineData(HttpStatusCode.InternalServerError, "500")]
    public async Task Jenkins_errors_are_explained(HttpStatusCode code, string expected)
    {
        var r = await ConnectionTester.TestJenkinsAsync(S(), default, new Handler(_ => new HttpResponseMessage(code)));
        Assert.False(r.Ok);
        Assert.Contains(expected, r.Message);
    }

    [Fact]
    public async Task Jenkins_network_failure_and_bad_url()
    {
        var r = await ConnectionTester.TestJenkinsAsync(S(), default, new Handler(_ => throw new HttpRequestException("sem rota")));
        Assert.False(r.Ok);
        Assert.Contains("sem rota", r.Message);
        Assert.False((await ConnectionTester.TestJenkinsAsync(S(url: "isto nao e url"), default)).Ok);
    }

    [Fact]
    public async Task Jenkins_over_plain_http_warns()
    {
        var r = await ConnectionTester.TestJenkinsAsync(S(url: "http://10.0.0.5:8080"), default, new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK)));
        Assert.True(r.Ok);
        Assert.Contains("HTTP sem criptografia", r.Message);
    }

    [Fact]
    public void Folder_test_required_optional_and_missing()
    {
        var dir = Path.GetTempPath();
        Assert.True(ConnectionTester.TestFolder("Pasta", dir, true).Ok);
        Assert.False(ConnectionTester.TestFolder("Pasta", "", true).Ok);
        var off = ConnectionTester.TestFolder("Pasta", " ", false);
        Assert.True(off.Ok);
        Assert.Contains("desligada", off.Message);
        var missing = ConnectionTester.TestFolder("Pasta", Path.Combine(dir, Guid.NewGuid().ToString("N")), true);
        Assert.False(missing.Ok);
        Assert.Contains("não encontrada", missing.Message);
    }

    [Fact]
    public async Task Svn_and_database_tests_require_configuration()
    {
        Assert.False((await ConnectionTester.TestSvnAsync(new AppSettings(), default)).Ok);
        Assert.False((await ConnectionTester.TestMySqlAsync(new AppSettings(), default)).Ok);
        Assert.False((await ConnectionTester.TestDiarioAsync(new AppSettings { DiarioHost = "", DiarioUser = "" }, default)).Ok);
    }
}
