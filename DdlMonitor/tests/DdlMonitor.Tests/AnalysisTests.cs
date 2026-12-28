using DdlMonitor.Analysis;
using DdlMonitor.Configuration;
using DdlMonitor.Database;
using DdlMonitor.Parsing;
using DdlMonitor.Reporting;
using DdlMonitor.Scripts;
using DdlMonitor.State;
using DdlMonitor.Svn;
using Microsoft.Extensions.Logging.Abstractions;

namespace DdlMonitor.Tests;

public class ObjectClassifierTests
{
    private static DbSchema Schema()
    {
        var s = new DbSchema();
        var t = new TableInfo();
        t.Columns["TCM_ARQUIV"] = "varchar(90)";
        t.Columns["QTD"] = "int(11)";
        t.Columns["VAL"] = "decimal(12,4)";
        t.Columns["NOVO"] = "varchar(10)";
        t.Indexes["IDX_A"] = new IndexInfo(true, ["TCM_ARQUIV", "TCM_ARQREL"]);
        t.Indexes["IDX_B"] = new IndexInfo(false, ["QTD"]);
        s.Tables["TCOCMD"] = t;
        return s;
    }

    private static ObjectStatus St(string sql) => ObjectClassifier.Classify(DdlParser.Parse(sql)[0], Schema()).Status;

    [Fact] public void Table_exists() => Assert.Equal(ObjectStatus.Applied, St("CREATE TABLE tcocmd (A int);"));
    [Fact] public void Table_missing() => Assert.Equal(ObjectStatus.Pending, St("CREATE TABLE DEL_TCOCMD (A int);"));
    [Fact] public void Column_exists_case_insensitive() => Assert.Equal(ObjectStatus.Applied, St("ALTER TABLE TCOCMD ADD novo varchar(10);"));
    [Fact] public void Column_missing() => Assert.Equal(ObjectStatus.Pending, St("ALTER TABLE TCOCMD ADD OUTRA int;"));
    [Fact] public void Column_in_absent_table_is_pending() => Assert.Equal(ObjectStatus.Pending, St("ALTER TABLE NAOEXISTE ADD X int;"));
    [Fact] public void Index_same_columns_applied() => Assert.Equal(ObjectStatus.Applied, St("ALTER TABLE TCOCMD ADD UNIQUE INDEX IDX_A(TCM_ARQUIV,TCM_ARQREL);"));
    [Fact] public void Index_missing() => Assert.Equal(ObjectStatus.Pending, St("ALTER TABLE TCOCMD ADD INDEX IDX_Z(QTD);"));
    [Fact] public void Index_with_other_columns_is_pending() => Assert.Equal(ObjectStatus.Pending, St("ALTER TABLE TCOCMD ADD INDEX IDX_B(QTD, VAL);"));
    [Fact] public void Unique_expected_but_index_is_not() => Assert.Equal(ObjectStatus.Pending, St("CREATE UNIQUE INDEX IDX_B ON TCOCMD(QTD);"));
    [Fact] public void Unverifiable_stays_unverifiable() => Assert.Equal(ObjectStatus.NotVerifiable, St("INSERT INTO X VALUES (1);"));

    [Theory]
    [InlineData("ALTER TABLE TCOCMD MODIFY QTD int;", ObjectStatus.Applied)]            // int(11) x int
    [InlineData("ALTER TABLE TCOCMD MODIFY VAL decimal(12,4) NOT NULL;", ObjectStatus.Applied)]
    [InlineData("ALTER TABLE TCOCMD MODIFY VAL decimal(14,4);", ObjectStatus.Pending)]
    [InlineData("ALTER TABLE TCOCMD MODIFY TCM_ARQUIV varchar(120);", ObjectStatus.Pending)]
    [InlineData("ALTER TABLE TCOCMD MODIFY QTD int unsigned;", ObjectStatus.Pending)]
    [InlineData("ALTER TABLE TCOCMD MODIFY QTD INTEGER;", ObjectStatus.Applied)]
    [InlineData("ALTER TABLE TCOCMD CHANGE QTD_OLD QTD int;", ObjectStatus.Applied)]
    [InlineData("ALTER TABLE TCOCMD CHANGE QTD OUTRO int;", ObjectStatus.Pending)]     // ainda com o nome antigo
    [InlineData("ALTER TABLE TCOCMD MODIFY NAOTEM int;", ObjectStatus.Pending)]
    public void Modify_and_change(string sql, ObjectStatus expected) => Assert.Equal(expected, St(sql));

    [Fact]
    public void Pending_detail_explains_type_mismatch()
    {
        var r = ObjectClassifier.Classify(DdlParser.Parse("ALTER TABLE TCOCMD MODIFY TCM_ARQUIV varchar(120);")[0], Schema());
        Assert.Contains("varchar(90)", r.Detail);
        Assert.Contains("varchar(120)", r.Detail);
    }
}

internal sealed class FakeSvn(Dictionary<string, List<SvnCommit>> commits) : ISvnClient
{
    public HashSet<string> Failing { get; } = [];
    public Task<IReadOnlyList<SvnCommit>> GetCommitsAsync(string folderUrl, long? afterRevision, DateOnly sinceDate, CancellationToken ct)
    {
        if (Failing.Contains(folderUrl)) throw new SvnException("svn log falhou em " + folderUrl);
        IReadOnlyList<SvnCommit> r = commits.GetValueOrDefault(folderUrl, []).Where(c => c.Revision > (afterRevision ?? 0)).ToList();
        return Task.FromResult(r);
    }
    public Task<IReadOnlyList<SvnCommit>> FindReqAsync(string folderUrl, int req, CancellationToken ct)
    {
        IReadOnlyList<SvnCommit> r = commits.GetValueOrDefault(folderUrl, []).Where(c => c.Req == req).ToList();
        return Task.FromResult(r);
    }
}

internal sealed class FakeSource(Dictionary<int, string> scripts) : IDdlSource
{
    public Task<DdlScriptResult> GetAsync(int req, CancellationToken ct) =>
        Task.FromResult(scripts.TryGetValue(req, out var t) ? new DdlScriptResult(new DdlScript(req, t, $"{req}.sql"), []) : DdlScriptResult.None);
}

internal sealed class FakeInspector(Dictionary<string, DbSchema> dbs) : ISchemaInspector
{
    public List<string> Loaded { get; } = [];
    public Task<DbSchema> LoadAsync(string database, IReadOnlyCollection<string> tables, CancellationToken ct)
    {
        Loaded.Add(database);
        if (!dbs.TryGetValue(database, out var s)) throw new SchemaException($"O banco modelo {database} nao existe.");
        return Task.FromResult(s);
    }
}

internal sealed class MemoryState : IStateStore
{
    public MonitorState State { get; set; } = new();
    public MonitorState Load() => State;
    public void Save(MonitorState state) => State = state;
}

public class MonitorRunnerTests
{
    private const string F72 = "svn://h/x/379.48.2.30.72.461";
    private const string F150 = "svn://h/x/379.48.2.30.74.150.100.21";
    private const string F45 = "svn://h/x/379.48.2.30.74.150.45.76";
    private const string Script = "CREATE TABLE TCOCMD(A int);\nCREATE TABLE DEL_TCOCMD(A int);\nALTER TABLE TCOCMD ADD UNIQUE INDEX IDX_TCOCMD_02(A);";

    private static SvnCommit C(long rev, string msg, string author = "ana") => new(rev, author, new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero), msg, []);

    private static DdlMonitorOptions Options() => new()
    {
        Svn = { Folders = [F72, F150, F45] },
        VersionMap =
        [
            new() { Prefix = "379.48.2.30.72", Database = "DB_72" },
            new() { Prefix = "379.48.2.30.74.150.100", Database = "DB_150_100" },
            new() { Prefix = "379.48.2.30.74.150.45", Database = "DB_150_45" },
        ],
    };

    private static DbSchema Empty() => new();
    private static DbSchema Full()
    {
        var s = new DbSchema();
        var t = new TableInfo();
        t.Columns["A"] = "int(11)";
        t.Indexes["IDX_TCOCMD_02"] = new IndexInfo(true, ["A"]);
        s.Tables["TCOCMD"] = t;
        s.Tables["DEL_TCOCMD"] = new TableInfo { Columns = { ["A"] = "int(11)" } };
        return s;
    }

    private static MonitorRunner Runner(DdlMonitorOptions o, FakeSvn svn, FakeSource src, FakeInspector insp, MemoryState st) =>
        new(o, svn, src, insp, new VersionDatabaseMapper(o.VersionMap), st, NullLogger<MonitorRunner>.Instance,
            () => new DateTimeOffset(2026, 6, 2, 8, 30, 0, TimeSpan.Zero));

    [Fact]
    public async Task Pending_req_in_two_versions_gives_the_expected_notice_and_exit_1()
    {
        var o = Options();
        var svn = new FakeSvn(new() { [F150] = [C(10, "Req. 474378 - x")], [F45] = [C(20, "\uFEFFReq. 474378 - y")], [F72] = [C(5, "merge sem req")] });
        var insp = new FakeInspector(new() { ["DB_150_100"] = Empty(), ["DB_150_45"] = Empty(), ["DB_72"] = Empty() });
        var r = await Runner(o, svn, new FakeSource(new() { [474378] = Script }), insp, new MemoryState()).RunAsync(false, [], default);

        Assert.Equal(1, r.ExitCode);
        var notice = Assert.Single(ReportFormatter.Notices(r));
        Assert.Equal("REQ 474378 saiu nas versoes 379.48.2.30.74.150.100.21 e 379.48.2.30.74.150.45.76. " +
                     "Aplicar em: DB_150_100 (faltam: TCOCMD, DEL_TCOCMD, IDX_TCOCMD_02); DB_150_45 (faltam: TCOCMD, DEL_TCOCMD, IDX_TCOCMD_02).", notice);
        Assert.DoesNotContain("DB_72", insp.Loaded);   // sem req nos commits: banco nem consultado
        Assert.Equal(2, insp.Loaded.Count);            // um carregamento por banco
    }

    [Fact]
    public async Task Second_run_without_news_gives_no_report()
    {
        var o = Options();
        var svn = new FakeSvn(new() { [F150] = [C(10, "Req. 474378")] });
        var st = new MemoryState();
        var insp = new FakeInspector(new() { ["DB_150_100"] = Empty() });
        var src = new FakeSource(new() { [474378] = Script });
        var first = await Runner(o, svn, src, insp, st).RunAsync(false, [], default);
        Assert.True(first.HasPending);
        var second = await Runner(o, svn, src, insp, st).RunAsync(false, [], default);
        Assert.False(second.HasContent);
        Assert.Equal(0, second.ExitCode);
        var again = await Runner(o, svn, src, insp, st).RunAsync(true, [], default);   // --tudo reavisa
        Assert.True(again.HasPending);
    }

    [Fact]
    public async Task Applied_later_clears_the_watch_without_new_notice()
    {
        var o = Options();
        var svn = new FakeSvn(new() { [F150] = [C(10, "Req. 474378")] });
        var st = new MemoryState();
        var src = new FakeSource(new() { [474378] = Script });
        await Runner(o, svn, src, new FakeInspector(new() { ["DB_150_100"] = Empty() }), st).RunAsync(false, [], default);
        Assert.Single(st.State.Watch);
        var r = await Runner(o, svn, src, new FakeInspector(new() { ["DB_150_100"] = Full() }), st).RunAsync(false, [], default);
        Assert.False(r.HasContent);
        Assert.Empty(st.State.Watch);
    }

    [Fact]
    public async Task Partial_progress_is_a_new_notice_with_only_what_is_left()
    {
        var o = Options();
        var svn = new FakeSvn(new() { [F150] = [C(10, "Req. 474378")] });
        var st = new MemoryState();
        var src = new FakeSource(new() { [474378] = Script });
        await Runner(o, svn, src, new FakeInspector(new() { ["DB_150_100"] = Empty() }), st).RunAsync(false, [], default);
        var half = Full();
        half.Tables.Remove("DEL_TCOCMD");
        var r = await Runner(o, svn, src, new FakeInspector(new() { ["DB_150_100"] = half }), st).RunAsync(false, [], default);
        Assert.Contains("faltam: DEL_TCOCMD)", Assert.Single(ReportFormatter.Notices(r)));
    }

    [Fact]
    public async Task Req_without_script_is_reported_once_and_rechecked_when_script_appears()
    {
        var o = Options();
        var svn = new FakeSvn(new() { [F72] = [C(7, "Req. 555", "bia")] });
        var st = new MemoryState();
        var insp = new FakeInspector(new() { ["DB_72"] = Empty() });

        var r1 = await Runner(o, svn, new FakeSource([]), insp, st).RunAsync(false, [], default);
        var ns = Assert.Single(r1.NoScript);
        Assert.Equal((555, 7L, "bia"), (ns.Req, ns.Revision, ns.Author));
        Assert.Equal(0, r1.ExitCode);

        var r2 = await Runner(o, svn, new FakeSource([]), insp, st).RunAsync(false, [], default);
        Assert.False(r2.HasContent);

        var r3 = await Runner(o, svn, new FakeSource(new() { [555] = "CREATE TABLE NOVA (A int);" }), insp, st).RunAsync(false, [], default);
        Assert.Equal(1, r3.ExitCode);
        Assert.Empty(r3.NoScript);
    }

    [Fact]
    public async Task Unverifiable_only_is_reported_once_with_exit_0()
    {
        var o = Options();
        var svn = new FakeSvn(new() { [F72] = [C(7, "Req. 9")] });
        var st = new MemoryState();
        var r = await Runner(o, svn, new FakeSource(new() { [9] = "INSERT INTO X VALUES (1);" }), new FakeInspector(new() { ["DB_72"] = Empty() }), st).RunAsync(false, [], default);
        Assert.Equal(0, r.ExitCode);
        Assert.Equal(ObjectStatus.NotVerifiable, Assert.Single(r.Rows).Result.Status);
        Assert.Contains("CONFERIR MANUALMENTE", ReportFormatter.ToText(r));
        Assert.Empty(st.State.Watch);
    }

    [Fact]
    public async Task Svn_failure_in_one_folder_does_not_stop_others_and_does_not_advance_it()
    {
        var o = Options();
        var svn = new FakeSvn(new() { [F150] = [C(10, "Req. 1")] });
        svn.Failing.Add(F72);
        var st = new MemoryState();
        var r = await Runner(o, svn, new FakeSource(new() { [1] = "CREATE TABLE T (A int);" }), new FakeInspector(new() { ["DB_150_100"] = Empty() }), st).RunAsync(false, [], default);
        Assert.Equal(2, r.ExitCode);
        Assert.Contains(r.Errors, e => e.Contains(F72));
        Assert.True(r.HasPending);
        Assert.False(st.State.LastRevision.ContainsKey(F72));
        Assert.Equal(10, st.State.LastRevision[F150]);
    }

    [Fact]
    public async Task Missing_model_database_is_an_error_and_keeps_the_item_for_next_time()
    {
        var o = Options();
        var svn = new FakeSvn(new() { [F72] = [C(3, "Req. 2")] });
        var st = new MemoryState();
        var r = await Runner(o, svn, new FakeSource(new() { [2] = "CREATE TABLE T (A int);" }), new FakeInspector([]), st).RunAsync(false, [], default);
        Assert.Equal(2, r.ExitCode);
        Assert.Contains(r.Errors, e => e.Contains("DB_72"));
        Assert.Single(st.State.Watch);
    }

    [Fact]
    public async Task Folder_without_mapping_warns_once_and_is_skipped()
    {
        var o = Options();
        o.Svn.Folders = ["svn://h/x/379.48.2.30.99.1"];
        var svn = new FakeSvn(new() { ["svn://h/x/379.48.2.30.99.1"] = [C(3, "Req. 2")] });
        var st = new MemoryState();
        var src = new FakeSource(new() { [2] = "CREATE TABLE T (A int);" });
        var r1 = await Runner(o, svn, src, new FakeInspector([]), st).RunAsync(false, [], default);
        Assert.Contains(r1.Warnings, w => w.Contains("VersionMap"));
        var r2 = await Runner(o, svn, src, new FakeInspector([]), st).RunAsync(false, [], default);
        Assert.False(r2.HasContent);
    }
}

public class ReportAndStateTests
{
    private static RunResult Sample()
    {
        var r = new RunResult { At = new DateTimeOffset(2026, 6, 2, 8, 30, 0, TimeSpan.Zero) };
        var obj = DdlParser.Parse("CREATE TABLE TCOCMD (A int);")[0];
        r.Rows.Add(new ReportRow(474378, "379.48.2.30.74.150.100.21", "DB_X", new ObjectResult(obj, ObjectStatus.Pending, "tabela nao existe"), 10, "ana;x", new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero)));
        r.NoScript.Add(new NoScriptReq(555, ["a", "b"], 7, "bia"));
        return r;
    }

    [Fact]
    public void Csv_has_the_required_columns_and_escapes_semicolons()
    {
        var lines = ReportFormatter.ToCsv(Sample()).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Req;Versao;Banco modelo;Objeto;Tipo;Situacao;Revisao;Autor;Data;Detalhe", lines[0]);
        Assert.StartsWith("474378;379.48.2.30.74.150.100.21;DB_X;TCOCMD;Tabela;Pendente;10;\"ana;x\";2026-06-01 10:00;", lines[1]);
        Assert.Contains("Sem script cadastrado", lines[2]);
    }

    [Fact]
    public void Text_has_sections()
    {
        var t = ReportFormatter.ToText(Sample());
        Assert.Contains("REQ 474378 saiu na versao 379.48.2.30.74.150.100.21. Aplicar em: DB_X (faltam: TCOCMD).", t);
        Assert.Contains("REQS SEM SCRIPT CADASTRADO", t);
        Assert.Contains("scripts/555.sql", t);
    }

    [Fact]
    public void Writer_creates_txt_and_csv_named_by_date_and_time()
    {
        using var t = new TempFolder();
        var (txt, csv) = ReportWriter.Write(Path.Combine(t.Path, "reports"), Sample());
        Assert.EndsWith("2026-06-02_0830.txt", txt);
        Assert.EndsWith("2026-06-02_0830.csv", csv);
        Assert.True(File.Exists(txt) && File.Exists(csv));
    }

    [Fact]
    public void State_round_trips_and_corrupt_file_is_an_error()
    {
        using var t = new TempFolder();
        var path = Path.Combine(t.Path, "state.json");
        var store = new JsonStateStore(path);
        Assert.Empty(store.Load().Watch);
        var s = new MonitorState();
        s.LastRevision["svn://a"] = 42;
        s.Watch.Add(new WatchItem { Req = 1, Folder = "svn://a", Revision = 42, Signature = "x" });
        store.Save(s);
        var back = store.Load();
        Assert.Equal(42, back.LastRevision["SVN://A"]);   // chave case-insensitive
        Assert.Equal("x", Assert.Single(back.Watch).Signature);
        File.WriteAllText(path, "{ nao e json");
        Assert.Throws<StateException>(() => store.Load());
    }

    [Fact]
    public void Smtp_message_has_all_recipients()
    {
        var m = SmtpNotifier.BuildMessage(new SmtpOptions { From = "a@x.com", To = "b@x.com; c@x.com" }, Sample());
        Assert.Equal(2, m.To.Count);
        Assert.Contains("1 req(s)", m.Subject);
    }
}

public class IgnoreAndExplainTests
{
    private const string F = "svn://h/x/379.48.2.30.74.150.100.21";
    private const string Script = "CREATE TABLE TCOCMD(A int);";
    private static SvnCommit C(long rev, string msg) => new(rev, "ana", new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero), msg, []);
    private static DdlMonitorOptions Options() => new()
    {
        Svn = { Folders = [F] },
        VersionMap = [new() { Prefix = "379.48.2.30.74.150.100", Database = "DB_X" }],
    };
    private static MonitorRunner Runner(DdlMonitorOptions o, FakeSvn svn, FakeInspector insp, MemoryState st) =>
        new(o, svn, new FakeSource(new() { [1] = Script }), insp, new VersionDatabaseMapper(o.VersionMap), st, NullLogger<MonitorRunner>.Instance,
            () => new DateTimeOffset(2026, 6, 2, 8, 30, 0, TimeSpan.Zero));

    [Fact]
    public void State_rules_match_by_folder_name_and_unignore_is_exact()
    {
        var st = new MonitorState();
        st.Watch.Add(new WatchItem { Req = 1, Folder = F });
        st.Ignore(1, "379.48.2.30.74.150.100.21", "falso alerta", DateTimeOffset.Now);
        Assert.Empty(st.Watch);
        Assert.True(st.IsIgnored(1, F));
        Assert.False(st.IsIgnored(1, "svn://h/x/outra"));
        Assert.False(st.IsIgnored(2, F));
        st.Ignore(3, "todas as pastas", "", DateTimeOffset.Now);
        Assert.True(st.IsIgnored(3, "svn://h/x/qualquer"));
        Assert.Equal(0, st.Unignore(1, null));   // regra e de uma pasta
        Assert.Equal(1, st.Unignore(1, F));
        Assert.False(st.IsIgnored(1, F));
    }

    [Fact]
    public async Task Ignored_req_is_never_checked_or_reported()
    {
        var o = Options();
        var st = new MemoryState();
        st.State.Ignore(1, null, "x", DateTimeOffset.Now);
        var insp = new FakeInspector(new() { ["DB_X"] = new DbSchema() });
        var r = await Runner(o, new FakeSvn(new() { [F] = [C(10, "Req. 1")] }), insp, st).RunAsync(false, [], default);
        Assert.False(r.HasContent);
        Assert.Empty(insp.Loaded);
        Assert.Empty(st.State.Watch);
    }

    [Fact]
    public async Task Ignoring_a_watched_item_drops_it_silently()
    {
        var o = Options();
        var st = new MemoryState();
        var svn = new FakeSvn(new() { [F] = [C(10, "Req. 1")] });
        var insp = new FakeInspector(new() { ["DB_X"] = new DbSchema() });
        Assert.True((await Runner(o, svn, insp, st).RunAsync(false, [], default)).HasPending);
        st.State.Ignored.Add(new IgnoreRule { Req = 1 });
        var again = await Runner(o, svn, insp, st).RunAsync(true, [], default);
        Assert.False(again.HasContent);
        Assert.Empty(st.State.Watch);
    }

    [Fact]
    public async Task Explainer_tells_commits_database_and_pending_objects()
    {
        var o = Options();
        var text = await new ReqExplainer(o, new FakeSvn(new() { [F] = [C(10, "Req. 1 x")] }), new FakeSource(new() { [1] = Script }),
            new FakeInspector(new() { ["DB_X"] = new DbSchema() }), new VersionDatabaseMapper(o.VersionMap), new MemoryState()).ExplainAsync(1, default);
        Assert.Contains("r10", text);
        Assert.Contains("Banco modelo: DB_X", text);
        Assert.Contains("[Pendente]", text);
        Assert.Contains("TCOCMD", text);
    }

    [Fact]
    public async Task Explainer_says_when_ignored_and_does_not_change_state()
    {
        var o = Options();
        var st = new MemoryState();
        st.State.Ignore(1, null, "nao vale", DateTimeOffset.Now);
        var text = await new ReqExplainer(o, new FakeSvn(new() { [F] = [C(10, "Req. 1")] }), new FakeSource(new() { [1] = Script }),
            new FakeInspector([]), new VersionDatabaseMapper(o.VersionMap), st).ExplainAsync(1, default);
        Assert.Contains("IGNORADO", text);
        Assert.Contains("nao vale", text);
        Assert.Empty(st.State.Watch);
    }

    [Fact]
    public async Task Explainer_reports_no_script()
    {
        var o = Options();
        var text = await new ReqExplainer(o, new FakeSvn(new() { [F] = [C(10, "Req. 9")] }), new FakeSource([]),
            new FakeInspector([]), new VersionDatabaseMapper(o.VersionMap), new MemoryState()).ExplainAsync(9, default);
        Assert.Contains("Sem script cadastrado", text);
    }
}

public class TrackingAndGenerateTests
{
    private const string F = "svn://h/x/379.48.2.30.74.150.100.21";
    private const string Script = "CREATE TABLE TCOCMD(A int);";
    private static SvnCommit C(long rev, string msg) => new(rev, "ana", new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero), msg, []);
    private static DdlMonitorOptions Options() => new()
    {
        Svn = { Folders = [F] },
        VersionMap = [new() { Prefix = "379.48.2.30.74.150.100", Database = "DB_X" }],
    };

    [Fact]
    public void Watch_item_reads_database_and_pending_objects_from_the_signature()
    {
        var w = new WatchItem { Signature = "DB_X|Column:SUBREL.REL_NOVTEL=Pending;Table:T2=Applied" };
        Assert.True(w.HasPending);
        Assert.Equal("DB_X", w.PendingDatabase);
        Assert.Equal(new[] { "SUBREL.REL_NOVTEL" }, w.PendingObjects);
        Assert.False(new WatchItem { Signature = "DB_X|Table:T=Applied" }.HasPending);
        Assert.False(new WatchItem().HasPending);
    }

    [Fact]
    public async Task Pending_that_becomes_applied_is_recorded_in_the_history()
    {
        var o = Options();
        var st = new MemoryState();
        var svn = new FakeSvn(new() { [F] = [C(10, "Req. 1")] });
        var schema = new DbSchema();
        var insp = new FakeInspector(new() { ["DB_X"] = schema });
        MonitorRunner Run() => new(o, svn, new FakeSource(new() { [1] = Script }), insp, new VersionDatabaseMapper(o.VersionMap), st,
            NullLogger<MonitorRunner>.Instance, () => new DateTimeOffset(2026, 6, 2, 8, 30, 0, TimeSpan.Zero));

        Assert.True((await Run().RunAsync(false, [], default)).HasPending);
        Assert.Single(st.State.Watch);
        Assert.Empty(st.State.Applied);

        schema.Tables["TCOCMD"] = new TableInfo();   // o DBA aplicou
        await Run().RunAsync(true, [], default);
        Assert.Empty(st.State.Watch);
        var a = Assert.Single(st.State.Applied);
        Assert.Equal(1, a.Req);
        Assert.Equal("DB_X", a.Database);
        Assert.Contains("TCOCMD", a.Objects);
    }

    [Fact]
    public async Task Generate_returns_pending_rows_per_database_and_does_not_touch_state()
    {
        var o = Options();
        var st = new MemoryState();
        var (result, notes) = await new ReqExplainer(o, new FakeSvn(new() { [F] = [C(10, "Req. 1 x")] }), new FakeSource(new() { [1] = Script }),
            new FakeInspector(new() { ["DB_X"] = new DbSchema() }), new VersionDatabaseMapper(o.VersionMap), st)
            .GenerateAsync(1, DateTimeOffset.Now, default);
        Assert.Empty(notes);
        var row = Assert.Single(result.Rows);
        Assert.Equal("DB_X", row.Database);
        Assert.Equal(ObjectStatus.Pending, row.Result.Status);
        Assert.Contains("CREATE TABLE TCOCMD", ScriptFileWriter.Build(result)["DB_X"]);
        Assert.Empty(st.State.Watch);
    }

    [Fact]
    public async Task Same_database_is_read_once_even_with_several_folders_and_time_is_reported()
    {
        const string F2 = "svn://h/x/379.48.2.30.74.150.100.22";
        var o = new DdlMonitorOptions
        {
            Svn = { Folders = [F, F2] },
            VersionMap = [new() { Prefix = "379.48.2.30.74.150.100", Database = "DB_X" }],
        };
        var insp = new FakeInspector(new() { ["DB_X"] = new DbSchema() });
        var svn = new FakeSvn(new() { [F] = [C(10, "Req. 1")], [F2] = [C(11, "Req. 1")] });
        var explainer = new ReqExplainer(o, svn, new FakeSource(new() { [1] = Script }), insp, new VersionDatabaseMapper(o.VersionMap), new MemoryState());

        var text = await explainer.ExplainAsync(1, default);
        Assert.Contains("379.48.2.30.74.150.100.21", text);
        Assert.Contains("379.48.2.30.74.150.100.22", text);
        Assert.Single(insp.Loaded);
        Assert.Contains("Tempo:", text);
        Assert.True(text.IndexOf("100.21", StringComparison.Ordinal) < text.LastIndexOf("100.22", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Generate_explains_why_there_is_nothing()
    {
        var o = Options();
        var (result, notes) = await new ReqExplainer(o, new FakeSvn(new() { [F] = [C(10, "Req. 9")] }), new FakeSource([]),
            new FakeInspector([]), new VersionDatabaseMapper(o.VersionMap), new MemoryState()).GenerateAsync(9, DateTimeOffset.Now, default);
        Assert.Empty(result.Rows);
        Assert.Contains(notes, n => n.Contains("Sem script"));
    }
}

public class ExplainSummaryTests
{
    private const string F = "svn://h/x/379.48.2.30.74.150.100.21";
    private const string Script = "CREATE TABLE TCOCMD(A int);";
    private static SvnCommit C(long rev, string msg) => new(rev, "ana", new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.Zero), msg, []);
    private static DdlMonitorOptions Options() => new()
    {
        Svn = { Folders = [F] },
        VersionMap = [new() { Prefix = "379.48.2.30.74.150.100", Database = "DB_X" }],
    };

    private static Task<(string Text, ReqSummary Summary)> Run(Dictionary<int, string> scripts, DbSchema schema, MemoryState? st = null, int req = 1)
    {
        var o = Options();
        return new ReqExplainer(o, new FakeSvn(new() { [F] = [C(10, "Req. " + req)] }), new FakeSource(scripts),
            new FakeInspector(new() { ["DB_X"] = schema }), new VersionDatabaseMapper(o.VersionMap), st ?? new MemoryState()).ExplainWithSummaryAsync(req, default);
    }

    [Fact]
    public async Task Pending_summary_counts_objects_per_folder_and_database()
    {
        var (_, s) = await Run(new() { [1] = Script }, new DbSchema());
        Assert.Equal(ReqStatus.Pending, s.Status);
        var f = Assert.Single(s.Folders);
        Assert.Equal("DB_X", f.Database);
        Assert.Equal(1, f.Pending);
    }

    [Fact]
    public async Task Applied_summary_when_everything_exists()
    {
        var schema = new DbSchema();
        schema.Tables["TCOCMD"] = new TableInfo();
        var (_, s) = await Run(new() { [1] = Script }, schema);
        Assert.Equal(ReqStatus.Applied, s.Status);
        Assert.Equal(0, s.Pending);
    }

    [Fact]
    public async Task Ignored_no_script_and_no_commit_have_their_own_status()
    {
        var st = new MemoryState();
        st.State.Ignore(1, null, "x", DateTimeOffset.Now);
        Assert.Equal(ReqStatus.Ignored, (await Run(new() { [1] = Script }, new DbSchema(), st)).Summary.Status);
        Assert.Equal(ReqStatus.NoScript, (await Run([], new DbSchema(), req: 1)).Summary.Status);

        var o = Options();
        var none = await new ReqExplainer(o, new FakeSvn(new() { [F] = [] }), new FakeSource([]), new FakeInspector([]),
            new VersionDatabaseMapper(o.VersionMap), new MemoryState()).ExplainWithSummaryAsync(5, default);
        Assert.Equal(ReqStatus.NoCommit, none.Summary.Status);
    }

    [Fact]
    public async Task Text_is_the_same_as_before()
    {
        var o = Options();
        var text = await new ReqExplainer(o, new FakeSvn(new() { [F] = [C(10, "Req. 1")] }), new FakeSource(new() { [1] = Script }),
            new FakeInspector(new() { ["DB_X"] = new DbSchema() }), new VersionDatabaseMapper(o.VersionMap), new MemoryState()).ExplainAsync(1, default);
        Assert.Contains("[Pendente]", text);
    }
}
