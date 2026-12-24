using DdlMonitor.Analysis;
using DdlMonitor.Configuration;
using DdlMonitor.Database;
using DdlMonitor.Svn;
using Microsoft.Extensions.Logging.Abstractions;

namespace DdlMonitor.Tests;

public class SvnVersionFoldersTests
{
    private static SvnCommit Commit(params SvnChangedPath[] paths) =>
        new(1, "ana", DateTimeOffset.UtcNow, "Req. 1", paths);

    [Fact]
    public void Monitored_version_folder_is_the_only_version()
    {
        var r = SvnVersionFolders.Expand("svn://h/x/379.48.2.30.72.461/", Commit(new SvnChangedPath("M", "/x/379.48.2.30.72.461/a.pas")));
        Assert.Equal(["svn://h/x/379.48.2.30.72.461"], r);
    }

    [Fact]
    public void Parent_folder_expands_to_the_versions_the_commit_touched()
    {
        var parent = "svn://h/Padrao/379.48.02.30.FECHADAS";
        var r = SvnVersionFolders.Expand(parent, Commit(
            new("M", "/Padrao/379.48.02.30.FECHADAS/379.48.2.30.74.150.100.21/src/a.pas"),
            new("M", "/Padrao/379.48.02.30.FECHADAS/379.48.2.30.74.150.100.21/src/b.pas"),
            new("M", "/Padrao/379.48.02.30.FECHADAS/379.48.2.30.72.461/c.pas"),
            new("A", "/Padrao/379.48.02.30.FECHADAS/379.48.2.30.99.1", IsCopy: true),   // copia: nao conta
            new("M", "/Padrao/379.48.02.30.FECHADAS/leiame.txt")));                      // nao e pasta de versao
        Assert.Equal([parent + "/379.48.2.30.72.461", parent + "/379.48.2.30.74.150.100.21"], r);
    }

    [Fact]
    public void Commit_outside_any_version_gives_nothing() =>
        Assert.Empty(SvnVersionFolders.Expand("svn://h/Padrao/FECHADAS", Commit(new SvnChangedPath("M", "/Outro/lugar/a.pas"))));

    [Theory]
    [InlineData("379.48.2.30.74.111_VALPEMEC", true)]
    [InlineData("379.48.2.30.72.461", true)]
    [InlineData("27.18.379", false)]
    [InlineData("379.48.02.REV.FECHADAs", false)]
    public void Version_dir_names(string name, bool expected) => Assert.Equal(expected, SvnVersionFolders.IsVersionDirName(name));

    [Fact]
    public void Parser_marks_copyfrom_paths()
    {
        var r = SvnLogParser.Parse("<log><logentry revision=\"1\"><paths><path action=\"A\" copyfrom-path=\"/a\" copyfrom-rev=\"1\">/b</path><path action=\"M\">/c</path></paths><msg>Req. 1</msg></logentry></log>");
        Assert.Equal([true, false], r[0].Paths.Select(p => p.IsCopy));
    }
}

public class ConventionDatabaseResolverTests
{
    private static readonly string[] Dbs =
    [
        "BANCO_AUTCOM_379_48_02_30_72", "BANCO_AUTCOM_379_48_02_30_74_111",
        "BANCO_AUTCOM_379_48_02_30_74_150_45", "banco_autcom_379_48_02_30_74_150_100", "OUTRO",
    ];

    [Theory]
    [InlineData("svn://h/x/379.48.2.30.72.461", "BANCO_AUTCOM_379_48_02_30_72")]
    [InlineData("379.48.2.30.74.111.196", "BANCO_AUTCOM_379_48_02_30_74_111")]
    [InlineData("379.48.2.30.74.150.45.76", "BANCO_AUTCOM_379_48_02_30_74_150_45")]
    [InlineData("379.48.2.30.74.150.100.21", "banco_autcom_379_48_02_30_74_150_100")]   // caixa do servidor
    public void Drops_the_build_segment(string folder, string db) => Assert.Equal(db, ConventionDatabaseResolver.Guess(folder, Dbs));

    [Theory]
    [InlineData("379.48.2.30.99.5")]            // banco nao existe
    [InlineData("379.48.2.30.74.111_VALPEMEC")] // sufixo nao segue a convencao
    [InlineData("27.18.379")]
    public void No_database_means_null(string folder) => Assert.Null(ConventionDatabaseResolver.Guess(folder, Dbs));

    [Fact]
    public void Explicit_map_wins_over_convention()
    {
        var map = new VersionDatabaseMapper([new VersionMapEntry { Prefix = "379.48.2.30.72", Database = "MEU_BANCO" }]);
        var r = new ConventionDatabaseResolver(map, Dbs);
        Assert.Equal("MEU_BANCO", r.ResolveDatabase("379.48.2.30.72.461"));
        Assert.Equal("BANCO_AUTCOM_379_48_02_30_74_111", r.ResolveDatabase("379.48.2.30.74.111.196"));
    }
}

public class RunnerWithParentFolderTests
{
    [Fact]
    public async Task Monitored_parent_folder_creates_one_watch_item_per_version_touched()
    {
        const string parent = "svn://h/Padrao/379.48.02.30.FECHADAS";
        var commit = new SvnCommit(10, "ana", new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero), "Req. 7",
            [new("M", "/Padrao/379.48.02.30.FECHADAS/379.48.2.30.72.461/a.pas"), new("M", "/Padrao/379.48.02.30.FECHADAS/379.48.2.30.74.111.196/a.pas")]);
        var o = new DdlMonitorOptions { Svn = { Folders = [parent] } };
        var st = new MemoryState();
        var dbs = new[] { "BANCO_AUTCOM_379_48_02_30_72", "BANCO_AUTCOM_379_48_02_30_74_111" };
        var insp = new FakeInspector(dbs.ToDictionary(d => d, _ => new DbSchema()));
        var runner = new MonitorRunner(o, new FakeSvn(new() { [parent] = [commit] }), new FakeSource(new() { [7] = "CREATE TABLE T (A int);" }),
            insp, new ConventionDatabaseResolver(new VersionDatabaseMapper([]), dbs), st, NullLogger<MonitorRunner>.Instance,
            () => new DateTimeOffset(2026, 6, 2, 8, 0, 0, TimeSpan.Zero));
        var r = await runner.RunAsync(false, [], default);
        Assert.Equal(2, r.Rows.Select(x => x.Version).Distinct().Count());
        Assert.Equal(10, st.State.LastRevision[parent]);
        Assert.Equal(1, r.ExitCode);
    }
}
