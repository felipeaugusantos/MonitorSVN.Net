using DdlMonitor.Analysis;
using DdlMonitor.Parsing;
using DdlMonitor.Reporting;
using Xunit;

namespace DdlMonitor.Tests;

public class ScriptFileTests
{
    private static ReportRow Row(int req, string db, string sql, ObjectStatus st, string? alt = null)
    {
        var obj = DdlParser.Parse(sql)[0];
        return new ReportRow(req, "379.48.2.30.74.150.100", db, new ObjectResult(obj, st, st == ObjectStatus.Pending ? "coluna nao existe" : ""),
            514166, "joao.campos", new DateTimeOffset(2026, 12, 24, 11, 28, 0, TimeSpan.Zero), alt);
    }

    private static RunResult Result(params ReportRow[] rows)
    {
        var r = new RunResult { At = new DateTimeOffset(2026, 12, 24, 11, 39, 0, TimeSpan.Zero) };
        r.Rows.AddRange(rows);
        return r;
    }

    [Fact]
    public void One_file_per_database_with_only_pending_commands_between_req_markers()
    {
        var files = ScriptFileWriter.Build(Result(
            Row(474007, "DB_A", "ALTER TABLE SUBREL ADD REL_NOVTEL int;", ObjectStatus.Pending),
            Row(474007, "DB_A", "ALTER TABLE OUTRA ADD X int;", ObjectStatus.Applied),
            Row(480000, "DB_B", "CREATE TABLE T1 (A int);", ObjectStatus.Pending),
            Row(480001, "DB_C", "ALTER TABLE T2 ADD B int;", ObjectStatus.NotVerifiable)));

        Assert.Equal(new[] { "DB_A", "DB_B" }, files.Keys.OrderBy(k => k));
        var a = files["DB_A"];
        Assert.Contains("USE `DB_A`;", a);
        Assert.Contains("-- >>> REQ 474007", a);
        Assert.Contains("-- <<< REQ 474007", a);
        Assert.Contains("ALTER TABLE SUBREL ADD REL_NOVTEL int;", a);
        Assert.DoesNotContain("OUTRA", a);          // ja aplicado: fora do arquivo
        Assert.DoesNotContain("DB_B", a);
    }

    [Fact]
    public void Status_of_the_alteration_and_missing_semicolon_are_handled()
    {
        var files = ScriptFileWriter.Build(Result(Row(1, "DB_A", "ALTER TABLE SUBREL ADD C int", ObjectStatus.Pending, "em andamento")));
        Assert.Contains("em andamento", files["DB_A"]);
        Assert.Contains("ADD C int;", files["DB_A"]);
        Assert.DoesNotContain(";;", files["DB_A"]);
    }

    [Fact]
    public void Write_creates_nothing_without_pending_and_one_sql_per_database_with_it()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ddl-scripts-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Empty(ScriptFileWriter.Write(dir, Result(Row(1, "DB_A", "ALTER TABLE T ADD C int;", ObjectStatus.Applied))));
            Assert.False(Directory.Exists(dir));

            var written = ScriptFileWriter.Write(dir, Result(Row(1, "DB_A", "ALTER TABLE T ADD C int;", ObjectStatus.Pending)));
            Assert.Single(written);
            Assert.Equal("DB_A.sql", Path.GetFileName(written[0]));
            Assert.Contains("ALTER TABLE T ADD C int;", File.ReadAllText(written[0]));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Folder_name_follows_the_report()
    {
        Assert.Equal(Path.Combine("x", "2026-12-24_1139_scripts"), ScriptFileWriter.FolderFor(Path.Combine("x", "2026-12-24_1139.txt")));
    }
}
