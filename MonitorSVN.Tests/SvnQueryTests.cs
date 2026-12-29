using MonitorSVN.Models;
using MonitorSVN.Services;

namespace MonitorSVN.Tests;

public class SvnQueryTests : IDisposable
{
    private const string Dir = "/Fontes/";
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "msvn-query-" + Guid.NewGuid().ToString("N"));

    public SvnQueryTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch (IOException) { } }

    private const string Xml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <log>
          <logentry revision="507110"><author>ana</author><date>2026-12-10T15:30:00.000000Z</date>
            <paths>
              <path action="M" kind="file">/Fontes/379.48.2.30.74.150/src/untA.pas</path>
              <path action="M" kind="file">/Fontes/379.48.2.30.74.152/src/untB.pas</path>
            </paths>
            <msg>Corrige o calculo do frete
        detalhe na segunda linha</msg></logentry>
          <logentry revision="507109"><author>bia</author><date>2026-12-10T12:00:00.000000Z</date>
            <paths><path action="M" kind="file">/Fontes/leiame.txt</path></paths>
            <msg>Ajusta o leiame</msg></logentry>
        </log>
        """;

    // ------------------------------------------------------------------ entrada

    [Theory]
    [InlineData("507109", 507109L)]
    [InlineData("r507109", 507109L)]
    [InlineData("  R42 ", 42L)]
    public void A_revision_number_is_recognised(string text, long expected)
    {
        Assert.True(SvnQuery.TryParseRevision(text, out var revision));
        Assert.Equal(expected, revision);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("frete")]
    [InlineData("r")]
    [InlineData("0")]
    [InlineData("12 34")]
    [InlineData("r12a")]
    public void Anything_else_is_a_text_search(string? text) => Assert.False(SvnQuery.TryParseRevision(text, out _));

    // ------------------------------------------------------------------ linhas

    [Fact]
    public void Rows_have_revision_author_message_and_the_versions_the_commit_touched()
    {
        var rows = SvnQuery.ParseRows(Xml, Dir);

        Assert.Equal(2, rows.Count);
        var first = rows.Single(r => r.Revision == 507110);
        Assert.Equal("ana", first.Author);
        Assert.Equal("379.48.2.30.74.150, 379.48.2.30.74.152", first.Versions);
        Assert.Equal("Corrige o calculo do frete", first.MessageFirstLine);
        Assert.Contains("segunda linha", first.Message);
        Assert.Equal(DateTime.Parse("2026-12-10T15:30:00Z").ToLocalTime(), first.Timestamp);
    }

    [Fact]
    public void A_commit_without_a_recognised_version_still_shows_up_with_the_version_blank()
    {
        var loose = SvnQuery.ParseRows(Xml, Dir).Single(r => r.Revision == 507109);
        Assert.Equal("", loose.Versions);
        Assert.Equal("Ajusta o leiame", loose.Message);
    }

    [Fact]
    public void Empty_log_gives_no_rows() => Assert.Empty(SvnQuery.ParseRows("<log></log>", Dir));

    // ------------------------------------------------------------------ varios diretorios

    [Fact]
    public void The_same_revision_in_two_directories_is_one_row_with_the_versions_joined()
    {
        var a = new SvnCommitRow(5, DateTime.Now, "ana", "379.1", "m");
        var b = new SvnCommitRow(5, DateTime.Now, "ana", "379.2, 379.1", "m");
        var c = new SvnCommitRow(9, DateTime.Now, "bia", "379.3", "n");

        var merged = SvnQuery.Merge(new[] { new[] { a, c }, new[] { b } }, 100);

        Assert.Equal(new long[] { 9, 5 }, merged.Select(r => r.Revision));   // mais novo primeiro
        Assert.Equal("379.1, 379.2", merged.Single(r => r.Revision == 5).Versions);
    }

    [Fact]
    public void Merge_respects_the_limit_keeping_the_newest()
    {
        var rows = Enumerable.Range(1, 10).Select(i => new SvnCommitRow(i, DateTime.Now, "a", "", "")).ToList();
        Assert.Equal(new long[] { 10, 9, 8 }, SvnQuery.Merge(new[] { rows }, 3).Select(r => r.Revision));
    }

    // ------------------------------------------------------------------ chamada ao svn

    /// <summary>"svn" de mentira: grava os argumentos recebidos e devolve o XML / o caminho do repositorio.</summary>
    private string FakeSvn(string? failOnDir = null)
    {
        File.WriteAllText(Path.Combine(_tmp, "log.xml"), Xml);
        var script = Path.Combine(_tmp, "svn.cmd");
        File.WriteAllText(script,
            "@echo off\r\n" +
            $"echo %* >> \"{_tmp}\\args.txt\"\r\n" +
            "if \"%1\"==\"info\" (echo ^^/Fontes& exit /b 0)\r\n" +
            (failOnDir is null ? "" : $"echo %* | findstr /C:\"{failOnDir}\" >nul && (echo svn: E170000: URL nao existe 1>&2& exit /b 1)\r\n") +
            $"type \"{_tmp}\\log.xml\"\r\n");
        return script;
    }

    private string[] ArgLines() => File.ReadAllLines(Path.Combine(_tmp, "args.txt"));

    private static AppSettings Settings(params string[] dirs) =>
        new() { SvnUrl = "svn://srv/repo", Directories = dirs.ToList() };

    [Fact]
    public async Task A_revision_query_asks_svn_for_exactly_that_revision()
    {
        var result = await SvnQuery.RunAsync(new SvnClient(FakeSvn()), Settings(Dir), "r507110", 30, 200, CancellationToken.None);

        Assert.Equal(2, result.Rows.Count);   // o fake devolve sempre o mesmo XML
        var call = ArgLines().First(l => l.StartsWith("log"));
        Assert.Contains("-r 507110", call);
        Assert.DoesNotContain("--search", call);
        Assert.Contains("svn://srv/repo/Fontes/", call);
    }

    [Fact]
    public async Task A_text_query_searches_the_message_over_the_chosen_period_with_a_limit()
    {
        await SvnQuery.RunAsync(new SvnClient(FakeSvn()), Settings(Dir), "frete", 30, 200, CancellationToken.None);

        var call = ArgLines().First(l => l.StartsWith("log"));
        Assert.Contains("--search=frete", call);
        Assert.Contains("-l 200", call);
        Assert.Contains("HEAD:{" + DateTime.Now.AddDays(-30).ToString("yyyy-MM-dd") + "}", call);
    }

    [Fact]
    public async Task A_revision_range_asks_svn_newest_first_with_a_limit_and_keeps_the_search_text()
    {
        var steps = new List<string>();
        var progress = new SyncProgress<(int Done, int Total, string Dir)>(p => steps.Add($"{p.Done}/{p.Total} {p.Dir}"));
        await SvnQuery.RunAsync(new SvnClient(FakeSvn()), Settings(Dir), "frete", 30, 200, CancellationToken.None, null, null, null, 510000, 510500, progress);

        var call = ArgLines().First(l => l.StartsWith("log"));
        Assert.Contains("-r 510500:510000", call);
        Assert.Contains("-l 200", call);
        Assert.Contains("--search=frete", call);
        Assert.DoesNotContain("HEAD", call);
        Assert.Single(steps);
        Assert.StartsWith("1/1 ", steps[0]);
    }

    [Fact]
    public async Task A_single_revision_operator_asks_for_exactly_that_revision()
    {
        await SvnQuery.RunAsync(new SvnClient(FakeSvn()), Settings(Dir), "", 30, 200, CancellationToken.None, null, null, null, 507110, 507110);
        var call = ArgLines().First(l => l.StartsWith("log"));
        Assert.Contains("-r 507110", call);
        Assert.DoesNotContain("-l ", call);
    }

    private sealed class SyncProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    [Fact]
    public async Task An_empty_query_lists_the_newest_commits_without_a_search()
    {
        await SvnQuery.RunAsync(new SvnClient(FakeSvn()), Settings(Dir), "", 7, 200, CancellationToken.None);
        Assert.DoesNotContain("--search", ArgLines().First(l => l.StartsWith("log")));
    }

    [Fact]
    public async Task A_directory_that_fails_is_reported_and_the_others_still_answer()
    {
        var svn = new SvnClient(FakeSvn(failOnDir: "Quebrado"));

        var result = await SvnQuery.RunAsync(svn, Settings("/Fontes/", "/Quebrado/"), "frete", 30, 200, CancellationToken.None);

        Assert.Equal(2, result.Rows.Count);
        var problem = Assert.Single(result.Problems);
        Assert.Contains("/Quebrado/", problem);
        Assert.Contains("URL nao existe", problem);
    }

    [Fact]
    public async Task Without_directories_or_url_the_query_explains_what_is_missing()
    {
        var svn = new SvnClient(FakeSvn());
        await Assert.ThrowsAsync<InvalidOperationException>(() => SvnQuery.RunAsync(svn, Settings(), "x", 30, 200, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SvnQuery.RunAsync(svn, new AppSettings { SvnUrl = "", Directories = { "/a/" } }, "x", 30, 200, CancellationToken.None));
    }
}
