using DdlMonitor.Analysis;
using DdlMonitor.Configuration;
using DdlMonitor.Database;
using DdlMonitor.Scripts;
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
    [InlineData("379.48.2.30.74.111_VALPEMEC")] // banco do cliente nao existe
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

public class FolderWithoutBuildTests
{
    private static readonly string[] Dbs =
    [
        "BANCO_AUTCOM_379_48_02_30_74_150", "BANCO_AUTCOM_379_48_02_30_74_150_100", "BANCO_AUTCOM_379_48_02_30_74_150_45",
        "BANCO_AUTCOM_379_48_02_30_74_74", "BANCO_AUTCOM_379_48_02_30_74_111",
    ];

    [Theory]
    [InlineData("379.48.2.30.74.150.100", "BANCO_AUTCOM_379_48_02_30_74_150_100")]      // pasta sem build: o nome inteiro
    [InlineData("379.48.2.30.74.150.100.21", "BANCO_AUTCOM_379_48_02_30_74_150_100")]   // com build: sem a ultima parte
    [InlineData("379.48.2.30.74.150.45", "BANCO_AUTCOM_379_48_02_30_74_150_45")]
    [InlineData("379.48.2.30.74.150.45.65", "BANCO_AUTCOM_379_48_02_30_74_150_45")]
    [InlineData("379.48.2.30.74.74.92", "BANCO_AUTCOM_379_48_02_30_74_74")]
    [InlineData("379.48.2.30.74.150", "BANCO_AUTCOM_379_48_02_30_74_150")]
    public void Full_name_first_then_without_build(string folder, string db) => Assert.Equal(db, ConventionDatabaseResolver.Guess(folder, Dbs));
}

public class NoDdlTests
{
    private const string F = "svn://h/x/379.48.2.30.72.461";

    private sealed class NoDdlSource : IDdlSource
    {
        public DdlScriptResult Result { get; set; } = new(null, [], NoDdl: true);
        public Task<DdlScriptResult> GetAsync(int req, CancellationToken ct) => Task.FromResult(Result);
    }

    private static MonitorRunner Runner(FakeSvn svn, IDdlSource src, MemoryState st, DateTimeOffset now) =>
        new(new DdlMonitorOptions { Svn = { Folders = [F] }, NoDdlGraceDays = 14 }, svn, src,
            new FakeInspector(new() { ["BANCO_AUTCOM_379_48_02_30_72"] = new DbSchema() }),
            new ConventionDatabaseResolver(new VersionDatabaseMapper([]), ["BANCO_AUTCOM_379_48_02_30_72"]), st,
            NullLogger<MonitorRunner>.Instance, () => now);

    private static SvnCommit C() => new(5, "ana", new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero), "Req. 9", []);
    private static readonly DateTimeOffset Day1 = new(2026, 6, 2, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Req_the_diario_says_has_no_ddl_is_silent_but_kept_for_a_while()
    {
        var st = new MemoryState();
        var svn = new FakeSvn(new() { [F] = [C()] });
        var src = new NoDdlSource();
        var r1 = await Runner(svn, src, st, Day1).RunAsync(false, [], default);
        Assert.False(r1.HasContent);
        Assert.Empty(r1.NoScript);
        Assert.Single(st.State.Watch);

        // o DDL e cadastrado no Diario depois do commit: passa a ser conferido e avisado
        src.Result = new DdlScriptResult(new DdlScript(9, "CREATE TABLE T (A int);", "Diario"), []);
        var r2 = await Runner(svn, src, st, Day1.AddDays(2)).RunAsync(false, [], default);
        Assert.Equal(1, r2.ExitCode);
    }

    [Fact]
    public async Task No_ddl_req_leaves_the_watch_after_the_grace_period()
    {
        var st = new MemoryState();
        var svn = new FakeSvn(new() { [F] = [C()] });
        var src = new NoDdlSource();
        await Runner(svn, src, st, Day1).RunAsync(false, [], default);
        await Runner(svn, src, st, Day1.AddDays(10)).RunAsync(false, [], default);
        Assert.Single(st.State.Watch);
        await Runner(svn, src, st, Day1.AddDays(20)).RunAsync(false, [], default);
        Assert.Empty(st.State.Watch);
    }

    [Fact]
    public async Task Diario_failure_is_not_no_ddl_and_still_reports_missing_script()
    {
        var st = new MemoryState();
        var src = new NoDdlSource { Result = new DdlScriptResult(null, ["Diario fora do ar"]) };
        var r = await Runner(new FakeSvn(new() { [F] = [C()] }), src, st, Day1).RunAsync(false, [], default);
        Assert.Single(r.NoScript);
    }

    [Fact]
    public async Task Composite_propagates_no_ddl_only_when_nobody_has_the_script()
    {
        var folderNone = new NoDdlSource { Result = DdlScriptResult.None };
        var r = await new CompositeDdlSource(folderNone, new NoDdlSource()).GetAsync(1, default);
        Assert.True(r.NoDdl);
        Assert.Null(r.Script);

        var has = new NoDdlSource { Result = new DdlScriptResult(new DdlScript(1, "x", "pasta"), []) };
        var r2 = await new CompositeDdlSource(has, new NoDdlSource()).GetAsync(1, default);
        Assert.False(r2.NoDdl);
    }
}

public class SourceFailureTests
{
    private const string F = "svn://h/x/379.48.2.30.72.461";
    private const string Db = "BANCO_AUTCOM_379_48_02_30_72";

    private sealed class Flaky : IDdlSource
    {
        public DdlScriptResult Result { get; set; } = new(null, ["Diario: nao foi possivel ler o req 9: timeout"], SourceFailed: true);
        public Task<DdlScriptResult> GetAsync(int req, CancellationToken ct) => Task.FromResult(Result);
    }

    private static MonitorRunner Runner(FakeSvn svn, IDdlSource src, MemoryState st) =>
        new(new DdlMonitorOptions { Svn = { Folders = [F] }, SourceFailureTolerance = 3 }, svn, src,
            new FakeInspector(new() { [Db] = new DbSchema() }),
            new ConventionDatabaseResolver(new VersionDatabaseMapper([]), [Db]), st, NullLogger<MonitorRunner>.Instance,
            () => new DateTimeOffset(2026, 6, 2, 8, 0, 0, TimeSpan.Zero));

    private static FakeSvn Svn() => new(new() { [F] = [new SvnCommit(5, "ana", new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero), "Req. 9", [])] });

    [Fact]
    public async Task Failing_source_is_silent_until_the_third_scan_then_reports_the_reason_once()
    {
        var st = new MemoryState();
        var src = new Flaky();
        var r1 = await Runner(Svn(), src, st).RunAsync(false, [], default);
        var r2 = await Runner(Svn(), src, st).RunAsync(false, [], default);
        Assert.False(r1.HasContent);
        Assert.False(r2.HasContent);
        Assert.Empty(r1.NoScript);

        var r3 = await Runner(Svn(), src, st).RunAsync(false, [], default);
        var err = Assert.Single(r3.Errors);
        Assert.Contains("9", err);
        Assert.Contains("3 varreduras", err);
        Assert.Contains("timeout", err);
        Assert.Empty(r3.NoScript);

        var r4 = await Runner(Svn(), src, st).RunAsync(false, [], default);
        Assert.Empty(r4.Errors);            // avisou uma vez so
        Assert.Single(st.State.Watch);      // e continua tentando
    }

    [Fact]
    public async Task Recovery_resets_the_counter_and_evaluates_normally()
    {
        var st = new MemoryState();
        var src = new Flaky();
        await Runner(Svn(), src, st).RunAsync(false, [], default);
        await Runner(Svn(), src, st).RunAsync(false, [], default);
        src.Result = new DdlScriptResult(new DdlScript(9, "CREATE TABLE T (A int);", "Diario"), []);
        var r = await Runner(Svn(), src, st).RunAsync(false, [], default);
        Assert.Equal(1, r.ExitCode);
        Assert.Empty(r.Errors);
        Assert.Equal(0, st.State.Watch.Single().FailCount);
    }

    [Fact]
    public async Task Composite_marks_failure_and_never_claims_no_ddl_when_a_source_failed()
    {
        var failing = new ThrowingSource();
        var noDdl = new Flaky { Result = new DdlScriptResult(null, [], NoDdl: true) };
        var r = await new CompositeDdlSource(noDdl, failing).GetAsync(1, default);
        Assert.True(r.SourceFailed);
        Assert.False(r.NoDdl);
        Assert.Contains("fora do ar", r.Warnings.Single());
    }

    private sealed class ThrowingSource : IDdlSource
    {
        public Task<DdlScriptResult> GetAsync(int req, CancellationToken ct) => throw new DdlSourceException("Diario fora do ar");
    }
}


public class ClientFolderTests
{
    private static readonly string[] Dbs = ["BANCO_AUTCOM_379_48_02_40_MENIL", "BANCO_AUTCOM_379_48_02_40_05", "BANCO_AUTCOM_379_48_02_40"];

    [Theory]
    [InlineData("379.48.02.40_MENIL_11092024", "BANCO_AUTCOM_379_48_02_40_MENIL")]   // a data nao entra
    [InlineData("svn://h/x/379.48.2.40_menil", "BANCO_AUTCOM_379_48_02_40_MENIL")]
    [InlineData("379.48.2.40-MENIL_1", "BANCO_AUTCOM_379_48_02_40_MENIL")]
    public void Client_folder_maps_to_version_plus_client(string folder, string db) =>
        Assert.Equal(db, ConventionDatabaseResolver.Guess(folder, Dbs));

    [Fact]
    public void Client_folder_without_its_database_is_unmapped_and_names_the_expected_one()
    {
        var r = new ConventionDatabaseResolver(new VersionDatabaseMapper([]), ["BANCO_AUTCOM_379_48_02_40"]);
        Assert.Null(r.ResolveDatabase("379.48.2.30.74.111_VALPEMEC"));
        Assert.Equal("BANCO_AUTCOM_379_48_02_30_74_111_VALPEMEC", r.ExpectedDatabase("379.48.2.30.74.111_VALPEMEC"));
        Assert.Null(r.ExpectedDatabase("27.18.379"));
    }

    [Fact]
    public async Task Warning_for_unmapped_folder_names_the_expected_database_and_not_the_version_map()
    {
        const string folder = "svn://h/x/379.48.2.30.74.111_VALPEMEC";
        var commit = new SvnCommit(3, "ana", new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero), "Req. 2", []);
        var runner = new MonitorRunner(new DdlMonitorOptions { Svn = { Folders = [folder] } }, new FakeSvn(new() { [folder] = [commit] }),
            new FakeSource(new() { [2] = "CREATE TABLE T (A int);" }), new FakeInspector([]),
            new ConventionDatabaseResolver(new VersionDatabaseMapper([]), []), new MemoryState(), NullLogger<MonitorRunner>.Instance,
            () => new DateTimeOffset(2026, 6, 2, 8, 0, 0, TimeSpan.Zero));
        var w = Assert.Single((await runner.RunAsync(false, [], default)).Warnings);
        Assert.Contains("esperado BANCO_AUTCOM_379_48_02_30_74_111_VALPEMEC", w);
        Assert.DoesNotContain("VersionMap", w);
    }
}

public class DdlVersionFilterTests
{
    [Theory]
    [InlineData("svn://h/x/379.48.2.30.74.150.100.21", "379.48.02.30")]
    [InlineData("379.48.2.30.72.461", "379.48.02.30")]
    [InlineData("379.48.2.40.5", "379.48.02.40")]
    [InlineData("379.48.02.40", "379.48.02.40")]
    public void Plain_folder_maps_to_its_ddl_line(string folder, string key) =>
        Assert.Equal([key], DdlVersionKeys.For(folder));

    [Fact]
    public void Client_folder_gets_the_line_and_the_client_versions()
    {
        var keys = DdlVersionKeys.For("379.48.02.40_MENIL_11092024")!;
        Assert.Equal(["379.48.02.40", "48.02.40.MENIL", "379.48.02.40.MENIL"], keys);
        Assert.True(DdlVersionKeys.Matches("48.02.40.MENIL", keys));
        Assert.True(DdlVersionKeys.Matches("48.02.40.menil", keys));
        Assert.False(DdlVersionKeys.Matches("48.02.40.MAZA", keys));
    }

    [Fact]
    public void Unknown_folder_format_has_no_keys_and_so_no_filter() => Assert.Null(DdlVersionKeys.For("27.18.379"));

    [Theory]
    [InlineData("379.48.02.30.FECHA", true)]
    [InlineData("379.48.02.30.DESEN", true)]
    [InlineData("379.48.02.40", false)]
    public void State_suffixes_are_ignored(string ddlVersion, bool expected) =>
        Assert.Equal(expected, DdlVersionKeys.Matches(ddlVersion, ["379.48.02.30"]));

    private static DdlScript Script() => new(1, "tudo", "Diario",
    [
        new DdlPart(null, "UPDATE LIVRE SET A=1"),
        new DdlPart("379.48.02.30", "ALTER TABLE T ADD LINHA30 int;"),
        new DdlPart("379.48.02.40", "ALTER TABLE T ADD LINHA40 int;"),
        new DdlPart("48.02.40.MENIL", "ALTER TABLE T ADD SOMENIL int;"),
    ]);

    [Fact]
    public void TextFor_keeps_unversioned_parts_and_only_the_matching_versions()
    {
        var t30 = Script().TextFor(DdlVersionKeys.For("379.48.2.30.74.150.100.21"));
        Assert.Contains("LINHA30", t30); Assert.Contains("LIVRE", t30);
        Assert.DoesNotContain("LINHA40", t30);

        var tMenil = Script().TextFor(DdlVersionKeys.For("379.48.02.40_MENIL_11092024"));
        Assert.Contains("LINHA40", tMenil); Assert.Contains("SOMENIL", tMenil);
        Assert.DoesNotContain("LINHA30", tMenil);

        Assert.Equal("tudo", Script().TextFor(null));                         // formato desconhecido: nao filtra
        Assert.Equal("tudo", new DdlScript(1, "tudo", "pasta").TextFor(["x"])); // arquivo da pasta: sem versao
    }

    [Fact]
    public void Builder_groups_rows_by_ddl_version()
    {
        DiarioRow R(string col, string v) => new(1, "T", 2, col, null, "INT", "", false, "", false, false, DiarioDdlBuilder.OpNew, v);
        var parts = DiarioDdlBuilder.BuildParts([R("A", "379.48.02.30"), R("B", "379.48.02.40"), R("C", "379.48.02.30")]);
        Assert.Equal(["379.48.02.30", "379.48.02.40"], parts.Select(p => p.Version));
        Assert.Contains("ADD A", parts[0].Text); Assert.Contains("ADD C", parts[0].Text);
        Assert.DoesNotContain("ADD B", parts[0].Text);
    }

    private sealed class VersionedSource : IDdlSource
    {
        public Task<DdlScriptResult> GetAsync(int req, CancellationToken ct) => Task.FromResult(new DdlScriptResult(
            new DdlScript(req, "tudo", "Diario", [new DdlPart("379.48.02.30", "CREATE TABLE T30 (A int);")]), []));
    }

    [Fact]
    public async Task Req_with_ddl_only_for_line_30_is_not_charged_on_a_line_40_folder()
    {
        const string f30 = "svn://h/x/379.48.2.30.74.111.196", f40 = "svn://h/x/379.48.2.40.5";
        var c = new SvnCommit(5, "ana", new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero), "Req. 478314", []);
        var dbs = new[] { "BANCO_AUTCOM_379_48_02_30_74_111", "BANCO_AUTCOM_379_48_02_40_05" };
        var st = new MemoryState();
        var runner = new MonitorRunner(new DdlMonitorOptions { Svn = { Folders = [f30, f40] } },
            new FakeSvn(new() { [f30] = [c], [f40] = [c] }), new VersionedSource(),
            new FakeInspector(dbs.ToDictionary(d => d, _ => new DbSchema())),
            new ConventionDatabaseResolver(new VersionDatabaseMapper([]), dbs), st, NullLogger<MonitorRunner>.Instance,
            () => new DateTimeOffset(2026, 6, 2, 8, 0, 0, TimeSpan.Zero));
        var r = await runner.RunAsync(false, [], default);
        Assert.Equal(["379.48.2.30.74.111.196"], r.Rows.Select(x => x.Version).Distinct());
        Assert.Equal(1, r.ExitCode);
        Assert.Single(st.State.Watch);   // a pasta 40.5 saiu do acompanhamento, a 30 continua pendente
    }
}

public class MazzaTests
{
    private static readonly string[] Dbs = ["BANCO_AUTCOM_379_48_02_40_MAZZA", "BANCO_AUTCOM_379_48_02_40_MENIL"];

    [Theory]
    [InlineData("379.48.02.40_MAZZA_01012025")]
    [InlineData("379.48.02.40_MAZA_01012025")]   // grafia com um Z so
    public void Mazza_folder_maps_to_the_mazza_database(string folder) =>
        Assert.Equal("BANCO_AUTCOM_379_48_02_40_MAZZA", ConventionDatabaseResolver.Guess(folder, Dbs));

    [Theory]
    [InlineData("379.48.02.40_MAZZA_01012025")]
    [InlineData("379.48.02.40_MAZA_01012025")]
    public void Mazza_folder_uses_the_ddl_written_as_MAZA(string folder) =>
        Assert.True(DdlVersionKeys.Matches("48.02.40.MAZA", DdlVersionKeys.For(folder)!));

    [Fact]
    public void Other_clients_are_not_mixed_up()
    {
        Assert.False(DdlVersionKeys.Matches("48.02.40.MAZA", DdlVersionKeys.For("379.48.02.40_MENIL_1")!));
        Assert.Equal(["MENIL"], ClientNames.Spellings("menil"));
        Assert.Equal(["MAZA", "MAZZA"], ClientNames.Spellings("maza"));
    }
}
