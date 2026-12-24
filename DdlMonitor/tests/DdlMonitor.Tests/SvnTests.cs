using DdlMonitor.Configuration;
using DdlMonitor.Database;
using DdlMonitor.Svn;

namespace DdlMonitor.Tests;

public class ReqExtractorTests
{
    [Theory]
    [InlineData("Req. 474378 - ajuste", 474378)]
    [InlineData("Req 474378", 474378)]
    [InlineData("req.: 12", 12)]
    [InlineData("\uFEFFReq. 99 texto", 99)]
    [InlineData("REQ:5", 5)]
    public void Extracts_number(string msg, int expected) => Assert.Equal(expected, ReqExtractor.Extract(msg));

    [Theory]
    [InlineData("Requisito sem numero")]
    [InlineData("Merge de versao")]
    [InlineData("")]
    [InlineData(null)]
    public void No_req(string? msg) => Assert.Null(ReqExtractor.Extract(msg));
}

public class SvnLogParserTests
{
    private const string Xml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <log>
        <logentry revision="1234">
        <author>joao</author>
        <date>2026-05-20T13:45:12.123456Z</date>
        <paths><path action="M" kind="file">/Padrao/x/a.pas</path><path action="A" kind="file">/Padrao/x/b.pas</path></paths>
        <msg>&#xFEFF;Req. 474378 - Ajuste de comandos açúcar</msg>
        </logentry>
        <logentry revision="1235"><author>maria</author><date>2026-05-21T08:00:00.000000Z</date><msg>sem req</msg></logentry>
        </log>
        """;

    [Fact]
    public void Parses_entries_with_bom_accents_and_paths()
    {
        var r = SvnLogParser.Parse(Xml);
        Assert.Equal(2, r.Count);
        Assert.Equal(1234, r[0].Revision);
        Assert.Equal("joao", r[0].Author);
        Assert.Equal(new DateTimeOffset(2026, 5, 20, 13, 45, 12, TimeSpan.Zero).AddTicks(1234560), r[0].Date);
        Assert.Equal("Req. 474378 - Ajuste de comandos açúcar", r[0].Message);
        Assert.Equal(474378, r[0].Req);
        Assert.Equal(["M", "A"], r[0].Paths.Select(p => p.Action));
        Assert.Null(r[1].Req);
        Assert.Empty(r[1].Paths);
    }

    [Fact] public void Empty_output_is_empty_list() => Assert.Empty(SvnLogParser.Parse("  "));
    [Fact] public void Invalid_xml_is_svn_exception() => Assert.Throws<SvnException>(() => SvnLogParser.Parse("<log><logentry>"));
}

public class SvnCliClientTests
{
    private sealed class FakeRunner(ProcessResult result) : IProcessRunner
    {
        public List<string> Args { get; } = [];
        public Task<ProcessResult> RunAsync(string file, IReadOnlyList<string> args, CancellationToken ct)
        {
            Args.AddRange(args);
            return Task.FromResult(result);
        }
    }

    private const string OneEntry = "<log><logentry revision=\"10\"><author>a</author><date>2026-01-01T00:00:00Z</date><msg>Req. 1</msg></logentry>" +
                                    "<logentry revision=\"11\"><author>a</author><date>2026-01-02T00:00:00Z</date><msg>Req. 2</msg></logentry></log>";

    [Fact]
    public async Task Since_date_uses_date_range_and_non_interactive_xml()
    {
        var run = new FakeRunner(new(0, OneEntry, ""));
        var c = new SvnCliClient(new SvnOptions(), run);
        var r = await c.GetCommitsAsync("svn://h/x", null, new DateOnly(2026, 1, 1), default);
        Assert.Equal(2, r.Count);
        Assert.Contains("{2026-01-01}:HEAD", run.Args);
        Assert.Contains("--xml", run.Args);
        Assert.Contains("-v", run.Args);
        Assert.Contains("--non-interactive", run.Args);
    }

    [Fact]
    public async Task After_revision_uses_next_revision_and_filters_older()
    {
        var run = new FakeRunner(new(0, OneEntry, ""));
        var r = await new SvnCliClient(new SvnOptions(), run).GetCommitsAsync("svn://h/x", 10, default, default);
        Assert.Contains("11:HEAD", run.Args);
        Assert.Equal(11, Assert.Single(r).Revision);
    }

    [Fact]
    public async Task No_such_revision_after_head_means_nothing_new()
    {
        var run = new FakeRunner(new(1, "", "svn: E160006: No such revision 99"));
        Assert.Empty(await new SvnCliClient(new SvnOptions(), run).GetCommitsAsync("svn://h/x", 98, default, default));
    }

    [Fact]
    public async Task Failure_is_a_clear_svn_exception_without_password()
    {
        var run = new FakeRunner(new(1, "", "svn: E170013: Unable to connect"));
        var c = new SvnCliClient(new SvnOptions { Username = "u", Password = "segredo" }, run);
        var ex = await Assert.ThrowsAsync<SvnException>(() => c.GetCommitsAsync("svn://h/x", null, new DateOnly(2026, 1, 1), default));
        Assert.Contains("svn://h/x", ex.Message);
        Assert.Contains("E170013", ex.Message);
        Assert.DoesNotContain("segredo", ex.Message);
        Assert.Contains("--no-auth-cache", run.Args);
    }

    [Fact]
    public async Task Search_passes_the_req()
    {
        var run = new FakeRunner(new(0, OneEntry, ""));
        await new SvnCliClient(new SvnOptions(), run).FindReqAsync("svn://h/x", 474378, default);
        Assert.Equal(["--search", "474378"], run.Args.SkipWhile(a => a != "--search").Take(2));
    }
}

public class VersionDatabaseMapperTests
{
    private static VersionDatabaseMapper Mapper() => new(new[]
    {
        new VersionMapEntry { Prefix = "379.48.2.30.72", Database = "DB_72" },
        new VersionMapEntry { Prefix = "379.48.2.30.74", Database = "DB_74" },
        new VersionMapEntry { Prefix = "379.48.2.30.74.111", Database = "DB_74_111" },
        new VersionMapEntry { Prefix = "379.48.2.30.74.150", Database = "DB_74_150" },
        new VersionMapEntry { Prefix = "379.48.2.30.74.150.45", Database = "DB_74_150_45" },
        new VersionMapEntry { Prefix = "379.48.2.30.74.150.100", Database = "DB_74_150_100" },
    });

    [Theory]
    [InlineData("svn://10.0.0.205/Padrao/379.48.02.30.FECHADAS/379.48.2.30.72.461", "DB_72")]
    [InlineData("379.48.2.30.74.111.196", "DB_74_111")]
    [InlineData("379.48.2.30.74.150.45.76", "DB_74_150_45")]
    [InlineData("379.48.2.30.74.150.100.21/", "DB_74_150_100")]
    [InlineData("379.48.2.30.74.150.100.99", "DB_74_150_100")]   // a build final muda
    [InlineData("379.48.02.30.74.150.100.21", "DB_74_150_100")]  // zero a esquerda
    [InlineData("379.48.2.30.74.150.7.1", "DB_74_150")]          // cai no prefixo mais curto
    [InlineData("379.48.2.30.74.12.1", "DB_74")]
    public void Longest_segment_prefix_wins(string folder, string db) => Assert.Equal(db, Mapper().Resolve(folder)?.Database);

    [Theory]
    [InlineData("379.48.2.30.73.5")]
    [InlineData("379.48.2.30.7")]        // 7 nao e prefixo de 72 nem de 74 (segmentos, nao texto)
    [InlineData("qualquer coisa")]
    public void Unmapped_returns_null(string folder) => Assert.Null(Mapper().Resolve(folder));
}
