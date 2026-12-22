using System.IO;
using System.Text;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class ScriptCheckerTests
{
    private const string Sample = @"/* REQUISITO: 481332 - 19/12/2026 */



ALTER TABLE CADPAG ADD CTP_VALCBS DECIMAL(12,2) DEFAULT 0;
ALTER TABLE CADPAG ADD CTP_VALIBU DECIMAL(12,2) DEFAULT 0;
ALTER TABLE DEL_CADPAG ADD CTP_VAL_IS DECIMAL(12,2) DEFAULT 0;
";

    private static DbSchema Schema(params (string T, string C, string Type)[] cols)
    {
        var s = new DbSchema();
        foreach (var c in cols) s.Add(c.T, c.C, c.Type);
        return s;
    }

    [Fact]
    public void Parser_splits_statements_and_reads_table_column_and_type()
    {
        var cmds = SqlScriptParser.Parse(Sample);
        Assert.Equal(3, cmds.Count);
        Assert.Equal(("CADPAG", "CTP_VALCBS", "DECIMAL(12,2)"), (cmds[0].Table, cmds[0].Column, cmds[0].Type));
        Assert.Contains("REQUISITO", cmds[0].Text);   // o comentario fica no primeiro comando
        Assert.StartsWith("ALTER TABLE CADPAG ADD CTP_VALIBU", cmds[1].Text);
    }

    [Fact]
    public void Parser_accepts_COLUMN_keyword_backticks_and_schema_prefix()
    {
        var c = Assert.Single(SqlScriptParser.Parse("alter table `db`.`cadpag` add column `x1` varchar( 30 ) not null;"));
        Assert.Equal(("cadpag", "x1", "varchar( 30 )"), (c.Table, c.Column, c.Type));
    }

    [Theory]
    [InlineData("ALTER TABLE T ADD INDEX ix (a);")]
    [InlineData("ALTER TABLE T ADD PRIMARY KEY (a);")]
    [InlineData("ALTER TABLE T ADD CONSTRAINT fk FOREIGN KEY (a) REFERENCES U(b);")]
    [InlineData("ALTER TABLE T ADD a INT, ADD b INT;")]
    [InlineData("ALTER TABLE T MODIFY a INT;")]
    [InlineData("INSERT INTO T VALUES (1);")]
    [InlineData("CREATE TABLE T (a INT);")]
    public void Parser_marks_everything_else_as_not_checkable(string sql)
    {
        var c = Assert.Single(SqlScriptParser.Parse(sql));
        Assert.False(c.IsAddColumn);
    }

    [Fact]
    public void Parser_ignores_semicolons_in_text_and_comments_and_comment_only_chunks()
    {
        var cmds = SqlScriptParser.Parse("-- nada; aqui\nINSERT INTO T VALUES ('a;b'); /* x; */\n-- fim");
        var c = Assert.Single(cmds);
        Assert.Contains("'a;b'", c.Text);
    }

    [Fact]
    public void Parser_keeps_a_script_with_DELIMITER_as_one_command()
    {
        var cmds = SqlScriptParser.Parse("DELIMITER $$\nCREATE PROCEDURE p() BEGIN SELECT 1; SELECT 2; END$$\nDELIMITER ;");
        Assert.Single(cmds);
    }

    [Fact]
    public void Existing_column_with_same_type_is_Exists_missing_is_Missing_other_size_is_Diverges()
    {
        var schema = Schema(("cadpag", "ctp_valcbs", "decimal(12,2)"), ("DEL_CADPAG", "CTP_VAL_IS", "decimal(10,2)"));
        var check = ScriptChecker.Check(Sample, schema);
        Assert.Equal(new[] { CmdState.Exists, CmdState.Missing, CmdState.Diverges }, check.Commands.Select(c => c.State));
        Assert.Equal("Rodar", check.StatusText);
        Assert.True(check.NeedsRun);
        Assert.Contains("decimal(10,2)", check.Commands[2].Detail);
    }

    [Fact]
    public void Missing_table_counts_as_missing()
    {
        var check = ScriptChecker.Check("ALTER TABLE NOVA ADD A INT;", new DbSchema());
        Assert.Equal(CmdState.Missing, check.Commands[0].State);
        Assert.Contains("tabela", check.Commands[0].Detail);
    }

    [Fact]
    public void Script_fully_present_is_already_applied_and_does_not_need_to_run()
    {
        var schema = Schema(("CADPAG", "CTP_VALCBS", "decimal(12,2)"), ("CADPAG", "CTP_VALIBU", "decimal(12,2)"), ("DEL_CADPAG", "CTP_VAL_IS", "decimal(12,2)"));
        var check = ScriptChecker.Check(Sample, schema);
        Assert.Equal("Já aplicado", check.StatusText);
        Assert.False(check.NeedsRun);
    }

    [Fact]
    public void Only_divergences_is_Divergente_and_does_not_enter_the_single_file()
    {
        var check = ScriptChecker.Check("ALTER TABLE T ADD A VARCHAR(10);", Schema(("T", "A", "varchar(5)")));
        Assert.Equal("Divergente", check.StatusText);
        Assert.False(check.NeedsRun);
    }

    [Fact]
    public void Statement_that_cannot_be_checked_still_needs_to_run()
    {
        var check = ScriptChecker.Check("UPDATE T SET A = 1;", new DbSchema());
        Assert.Equal("Não verificável", check.StatusText);
        Assert.True(check.NeedsRun);
    }

    [Theory]
    [InlineData("DECIMAL(12,2)", "decimal(12,2)", true)]
    [InlineData("DECIMAL(12, 2)", "decimal(12,2)", true)]
    [InlineData("DECIMAL(12,2)", "decimal(10,2)", false)]
    [InlineData("DECIMAL(12,2)", "decimal(12,3)", false)]
    [InlineData("NUMERIC(12,2)", "decimal(12,2)", true)]
    [InlineData("VARCHAR(50)", "varchar(50)", true)]
    [InlineData("VARCHAR(50)", "varchar(40)", false)]
    [InlineData("VARCHAR", "varchar(40)", true)]
    [InlineData("INT", "int(11)", true)]
    [InlineData("INTEGER", "int", true)]
    [InlineData("INT(10)", "int", true)]
    [InlineData("INT", "int unsigned", false)]
    [InlineData("INT UNSIGNED", "int(10) unsigned", true)]
    [InlineData("INT", "bigint(20)", false)]
    [InlineData("DATE", "datetime", false)]
    [InlineData("BOOLEAN", "tinyint(1)", true)]
    public void Type_comparison(string expected, string actual, bool match) =>
        Assert.Equal(match, ScriptChecker.TypeMatches(expected, actual));

    [Fact]
    public void Combine_writes_only_the_missing_commands_and_notes_divergences()
    {
        using var t = new TempFolder();
        var dir = Directory.CreateDirectory(System.IO.Path.Combine(t.Path, "v1", "SCRIPTS")).FullName;
        File.WriteAllBytes(System.IO.Path.Combine(dir, "SCRIPT_1.sql"), Encoding.Latin1.GetBytes(Sample + "-- ação\n"));
        File.WriteAllText(System.IO.Path.Combine(dir, "SCRIPT_2.sql"), "ALTER TABLE X ADD A INT;");
        var rows = ScriptScanner.Scan(t.Path, new[] { "v1" }, "SCRIPTS", new List<string>());
        var schema = Schema(("CADPAG", "CTP_VALCBS", "decimal(12,2)"), ("DEL_CADPAG", "CTP_VAL_IS", "decimal(10,2)"), ("X", "A", "int(11)"));
        foreach (var r in rows) r.Check = ScriptChecker.Check(r.ReadText(), schema);

        var text = Encoding.Latin1.GetString(ScriptScanner.Combine(rows, new List<string>()));
        Assert.Contains("ALTER TABLE CADPAG ADD CTP_VALIBU", text);            // falta
        Assert.DoesNotContain("ADD CTP_VALCBS", text);                          // ja existe
        Assert.Contains("-- DIVERGE (nao incluido)", text);                     // diverge
        Assert.DoesNotContain("SCRIPT_2.sql", text);                            // ja aplicado: fora
        Assert.Contains("1 de 3 comando(s)", text);
    }

    [Fact]
    public void Scan_does_not_change_the_script_files()
    {
        using var t = new TempFolder();
        var dir = Directory.CreateDirectory(System.IO.Path.Combine(t.Path, "v1", "SCRIPTS")).FullName;
        var file = System.IO.Path.Combine(dir, "SCRIPT_1.sql");
        File.WriteAllText(file, Sample);
        File.SetLastWriteTimeUtc(file, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        var rows = ScriptScanner.Scan(t.Path, new[] { "v1" }, "SCRIPTS", new List<string>());
        rows[0].Check = ScriptChecker.Check(rows[0].ReadText(), new DbSchema());
        ScriptScanner.Combine(rows, new List<string>());
        Assert.Equal(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), File.GetLastWriteTimeUtc(file));
        Assert.Equal(Sample, File.ReadAllText(file));
    }
}
