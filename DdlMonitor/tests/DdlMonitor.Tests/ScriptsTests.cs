using System.Text;
using DdlMonitor.Configuration;
using DdlMonitor.Scripts;

namespace DdlMonitor.Tests;

public sealed class TempFolder : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ddlmon_" + Guid.NewGuid().ToString("N"));
    public TempFolder() => Directory.CreateDirectory(Path);
    public string Write(string name, string text, Encoding? enc = null)
    {
        var p = System.IO.Path.Combine(Path, name);
        File.WriteAllText(p, text, enc ?? new UTF8Encoding(false));
        return p;
    }
    public void Dispose() { try { Directory.Delete(Path, true); } catch { } }
}

public class FolderDdlSourceTests
{
    [Fact]
    public async Task Reads_req_file_and_suffixed_files_in_alphabetical_order_ignoring_others()
    {
        using var t = new TempFolder();
        t.Write("474378.sql", "CREATE TABLE A (X int);");
        t.Write("474378_02.sql", "CREATE TABLE B (X int);");
        t.Write("4743781.sql", "CREATE TABLE OUTRO (X int);");   // outro req
        t.Write("_modelo.sql", "CREATE TABLE MODELO (X int);");   // ignorado
        var r = await new FolderDdlSource(t.Path).GetAsync(474378, default);
        Assert.NotNull(r.Script);
        Assert.Equal("474378.sql, 474378_02.sql", r.Script!.Origin);
        Assert.Contains("TABLE A", r.Script.Text);
        Assert.Contains("TABLE B", r.Script.Text);
        Assert.DoesNotContain("OUTRO", r.Script.Text);
        Assert.DoesNotContain("MODELO", r.Script.Text);
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public async Task Missing_file_returns_none()
    {
        using var t = new TempFolder();
        var r = await new FolderDdlSource(t.Path).GetAsync(1, default);
        Assert.Null(r.Script);
    }

    [Fact]
    public async Task Empty_and_comment_only_files_warn_without_failing()
    {
        using var t = new TempFolder();
        t.Write("10.sql", "  \n");
        t.Write("10_b.sql", "-- so comentario");
        t.Write("10_c.sql", "CREATE TABLE OK (X int);");
        var r = await new FolderDdlSource(t.Path).GetAsync(10, default);
        Assert.Equal("10_c.sql", r.Script!.Origin);
        Assert.Equal(2, r.Warnings.Count);
        Assert.Contains(r.Warnings, w => w.StartsWith("10.sql") && w.Contains("vazio"));
        Assert.Contains(r.Warnings, w => w.StartsWith("10_b.sql") && w.Contains("reconhecivel"));
    }

    [Fact]
    public async Task Only_invalid_files_gives_no_script_but_warnings()
    {
        using var t = new TempFolder();
        t.Write("7.sql", "");
        var r = await new FolderDdlSource(t.Path).GetAsync(7, default);
        Assert.Null(r.Script);
        Assert.Single(r.Warnings);
    }

    [Fact]
    public async Task Latin1_file_is_decoded()
    {
        using var t = new TempFolder();
        t.Write("5.sql", "ALTER TABLE T ADD COL varchar(5) COMMENT 'ação';", Encoding.Latin1);
        var r = await new FolderDdlSource(t.Path).GetAsync(5, default);
        Assert.Contains("ação", r.Script!.Text);
    }

    [Fact]
    public void Names_outside_convention_are_reported()
    {
        using var t = new TempFolder();
        t.Write("474378.sql", "x");
        t.Write("474378_02.sql", "x");
        t.Write("req474378.sql", "x");
        t.Write("_modelo.sql", "x");
        var w = new FolderDdlSource(t.Path).FolderWarnings();
        Assert.Equal("req474378.sql", Assert.Single(w).Split(':')[0]);
    }
}

public class ScriptEncodingTests
{
    [Fact] public void Utf8_with_bom() => Assert.Equal("é", ScriptEncoding.Decode([0xEF, 0xBB, 0xBF, 0xC3, 0xA9]));
    [Fact] public void Utf8_without_bom() => Assert.Equal("é", ScriptEncoding.Decode([0xC3, 0xA9]));
    [Fact] public void Invalid_utf8_falls_back_to_latin1() => Assert.Equal("é", ScriptEncoding.Decode([0xE9]));
    [Fact] public void Utf16_with_bom() => Assert.Equal("é", ScriptEncoding.Decode([0xFF, 0xFE, 0xE9, 0x00]));
}

public class ScriptFolderInitializerTests
{
    [Fact]
    public void Creates_folder_readme_and_model_without_overwriting()
    {
        using var t = new TempFolder();
        var folder = Path.Combine(t.Path, "scripts");
        ScriptFolderInitializer.EnsureFolder(folder);
        Assert.True(File.Exists(Path.Combine(folder, "LEIA-ME.txt")));
        Assert.True(File.Exists(Path.Combine(folder, "_modelo.sql")));
        File.WriteAllText(Path.Combine(folder, "LEIA-ME.txt"), "meu");
        ScriptFolderInitializer.EnsureFolder(folder);
        Assert.Equal("meu", File.ReadAllText(Path.Combine(folder, "LEIA-ME.txt")));
    }

    [Fact]
    public void New_req_file_gets_header_and_refuses_to_overwrite()
    {
        using var t = new TempFolder();
        var path = ScriptFolderInitializer.CreateForReq(t.Path, 474378, "Tabela TCOCMD", new DateOnly(2026, 5, 20));
        var text = File.ReadAllText(path);
        Assert.Equal("474378.sql", Path.GetFileName(path));
        Assert.Contains("-- Req:       474378", text);
        Assert.Contains("Tabela TCOCMD", text);
        Assert.Contains("2026-05-20", text);
        Assert.DoesNotContain("{REQ}", text);
        Assert.Throws<IOException>(() => ScriptFolderInitializer.CreateForReq(t.Path, 474378, "", new DateOnly(2026, 5, 20)));
    }
}

public class DiarioDdlBuilderTests
{
    private static DiarioRow Row(string table, string col, int type, int op, string t = "VARCHAR", string size = "10",
        bool notNull = false, string def = "", bool auto = false, bool pk = false, string? old = null) =>
        new(1, table, type, col, old, t, size, notNull, def, auto, pk, op);

    [Fact]
    public void Alter_rows_become_one_command_each()
    {
        var sql = DiarioDdlBuilder.Build([
            Row("REFPRE", "A", 2, 100),
            Row("REFPRE", "B", 2, 100, "DECIMAL", "12,4", def: "0"),
            Row("REFPRE", "C", 2, 200, "CHAR", "1", notNull: true),
            Row("REFPRE", "N", 2, 300, old: "O"),
            Row("REFPRE", "X", 2, 400),
        ]);
        Assert.Equal(
            "ALTER TABLE REFPRE ADD A VARCHAR(10) DEFAULT NULL;\n" +
            "ALTER TABLE REFPRE ADD B DECIMAL(12,4) DEFAULT 0;\n" +
            "ALTER TABLE REFPRE MODIFY C CHAR(1) NOT NULL;\n" +
            "ALTER TABLE REFPRE CHANGE O N VARCHAR(10) DEFAULT NULL;\n" +
            "ALTER TABLE REFPRE DROP X;\n", sql);
    }

    [Fact]
    public void Create_rows_become_create_table_with_primary_key()
    {
        var sql = DiarioDdlBuilder.Build([
            Row("TCOCMD", "COD", 1, 100, "INT", "", notNull: true, auto: true, pk: true),
            Row("TCOCMD", "NOME", 1, 100),
        ]);
        Assert.Contains("CREATE TABLE TCOCMD(", sql);
        Assert.Contains("COD INT NOT NULL AUTO_INCREMENT", sql);
        Assert.Contains("PRIMARY KEY (COD)", sql);
        Assert.Contains("ENGINE=INNODB CHARSET=LATIN1;", sql);
        // e o parser do monitor entende o que o gerador produz
        var objs = DdlMonitor.Parsing.DdlParser.Parse(sql);
        Assert.Equal(("TCOCMD", DdlMonitor.Parsing.ObjectKind.Table), (objs[0].Name, objs[0].Kind));
    }

    [Fact] public void No_rows_is_empty() => Assert.Equal("", DiarioDdlBuilder.Build([]));
}

public class CompositeAndOptionsTests
{
    private sealed class Fake(DdlScriptResult? res = null, bool throws = false) : IDdlSource
    {
        public int Calls;
        public Task<DdlScriptResult> GetAsync(int req, CancellationToken ct)
        {
            Calls++;
            if (throws) throw new DdlSourceException("Diario fora do ar");
            return Task.FromResult(res ?? DdlScriptResult.None);
        }
    }

    [Fact]
    public async Task First_source_with_script_wins_and_next_is_not_called()
    {
        var a = new Fake(new DdlScriptResult(new DdlScript(1, "x", "pasta"), ["aviso a"]));
        var b = new Fake();
        var r = await new CompositeDdlSource(a, b).GetAsync(1, default);
        Assert.Equal("pasta", r.Script!.Origin);
        Assert.Equal(0, b.Calls);
        Assert.Equal(["aviso a"], r.Warnings);
    }

    [Fact]
    public async Task Failing_source_becomes_warning_and_falls_through()
    {
        var b = new Fake(new DdlScriptResult(new DdlScript(1, "y", "diario"), []));
        var r = await new CompositeDdlSource(new Fake(throws: true), b).GetAsync(1, default);
        Assert.Equal("diario", r.Script!.Origin);
        Assert.Contains("Diario fora do ar", r.Warnings);
    }

    [Fact]
    public async Task All_sources_empty_returns_none()
    {
        var r = await new CompositeDdlSource(new Fake(), new Fake()).GetAsync(1, default);
        Assert.Null(r.Script);
    }

    [Fact]
    public void Start_date_rules()
    {
        var today = new DateOnly(2026, 6, 10);
        Assert.Equal(new DateOnly(2026, 5, 11), new DdlMonitorOptions().ResolveStartDate(today));
        Assert.Equal(new DateOnly(2026, 1, 5), new DdlMonitorOptions { StartDate = "2026-01-05" }.ResolveStartDate(today));
        Assert.Throws<InvalidOperationException>(() => new DdlMonitorOptions { StartDate = "05/01/2026" }.ResolveStartDate(today));
    }

    [Fact]
    public void Validate_reports_missing_folders_and_diario_user()
    {
        var o = new DdlMonitorOptions { Diario = { Enabled = true, Host = "h" } };
        var e = o.Validate();
        Assert.Contains(e, x => x.StartsWith("Svn.Folders"));
        Assert.Contains(e, x => x.StartsWith("Diario.Enabled"));
    }

    [Fact]
    public void Load_reads_json_and_environment_overrides()
    {
        using var t = new TempFolder();
        t.Write("appsettings.json", """{ "Svn": { "Folders": ["svn://x/a"] }, "Mysql": { "Host": "h", "Port": 43309 } }""");
        Environment.SetEnvironmentVariable("DDLMONITOR_Mysql__Password", "senha");
        try
        {
            var o = DdlMonitorOptions.Load(t.Path);
            Assert.Equal(["svn://x/a"], o.Svn.Folders);
            Assert.Equal(43309, o.Mysql.Port);
            Assert.Equal("senha", o.Mysql.Password);
        }
        finally { Environment.SetEnvironmentVariable("DDLMONITOR_Mysql__Password", null); }
    }
}

public class DiarioFreeScriptTests
{
    [Fact]
    public void Csq_marker_becomes_line_break_and_blank_is_empty()
    {
        Assert.Equal("INSERT INTO A VALUES (1);\nINSERT INTO A VALUES (2);", DiarioDdlBuilder.FreeScript("  INSERT INTO A VALUES (1);<<csq>>INSERT INTO A VALUES (2);  "));
        Assert.Equal("", DiarioDdlBuilder.FreeScript("  <<csq>> \r\n"));
        Assert.Equal("", DiarioDdlBuilder.FreeScript(null));
    }

    [Fact]
    public void Combine_orders_before_ddl_after_and_drops_empty_parts()
    {
        var text = DiarioDdlBuilder.Combine(["UPDATE A SET X=1"], "ALTER TABLE A ADD Y int;", ["INSERT INTO B VALUES (1)"]);
        Assert.True(text.IndexOf("UPDATE") < text.IndexOf("ALTER") && text.IndexOf("ALTER") < text.IndexOf("INSERT"));
        Assert.Equal("", DiarioDdlBuilder.Combine([], "", []));
        Assert.Equal("ALTER TABLE A ADD Y int;", DiarioDdlBuilder.Combine([], "ALTER TABLE A ADD Y int;", []));
    }

    [Fact]
    public void Free_data_commands_become_unverifiable_and_hidden_ddl_is_still_checked()
    {
        // script sem ';' no fim nao pode "grudar" no comando seguinte
        var text = DiarioDdlBuilder.Combine(["UPDATE CAMETI SET A=1"], "", ["ALTER TABLE T ADD COL1 int"]);
        var objs = DdlMonitor.Parsing.DdlParser.Parse(text);
        Assert.Equal([DdlMonitor.Parsing.ObjectKind.Unverifiable, DdlMonitor.Parsing.ObjectKind.Column], objs.Select(o => o.Kind));
        Assert.Contains("UPDATE CAMETI", objs[0].Source);
    }
}

public class AlterationStatusTests
{
    [Theory]
    [InlineData("N", "em andamento")]
    [InlineData("a", "aberta")]
    [InlineData("C", "a corrigir")]
    [InlineData("B", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Status_text_maps_the_diario_codes(string? code, string? expected) =>
        Assert.Equal(expected, DdlMonitor.Scripts.DiarioDdlBuilder.StatusText(code));

    [Fact]
    public void Notice_warns_when_the_alteration_is_still_in_progress()
    {
        var obj = DdlMonitor.Parsing.DdlParser.Parse("CREATE TABLE UNEXML(A int);")[0];
        var r = new DdlMonitor.Analysis.RunResult();
        r.Rows.Add(new DdlMonitor.Analysis.ReportRow(452883, "379.48.2.30.74.150.100", "DB_X",
            new DdlMonitor.Analysis.ObjectResult(obj, DdlMonitor.Analysis.ObjectStatus.Pending, "tabela nao existe"), 1, "ana", DateTimeOffset.Now, "em andamento"));
        var n = Assert.Single(DdlMonitor.Reporting.ReportFormatter.Notices(r));
        Assert.Contains("alteracao no Diario esta em andamento", n);
        r.Rows[0] = r.Rows[0] with { AlterationStatus = null };
        Assert.DoesNotContain("Atencao", DdlMonitor.Reporting.ReportFormatter.Notices(r)[0]);
    }
}
