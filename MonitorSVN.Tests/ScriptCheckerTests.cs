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
    [InlineData("ALTER TABLE T ADD UNIQUE (a);")]
    [InlineData("ALTER TABLE T RENAME TO U;")]
    [InlineData("ALTER TABLE T ADD a INT, RENAME TO U;")]
    [InlineData("INSERT INTO T VALUES (1);")]
    [InlineData("UPDATE T SET A = 1;")]
    public void Parser_marks_everything_else_as_not_checkable(string sql)
    {
        var c = Assert.Single(SqlScriptParser.Parse(sql));
        Assert.False(c.IsCheckable);
    }

    [Theory]
    [InlineData("ALTER TABLE T ADD INDEX ix (a);", SqlKind.CreateIndex)]
    [InlineData("ALTER TABLE T ADD UNIQUE KEY uk (a);", SqlKind.CreateIndex)]
    [InlineData("ALTER TABLE T MODIFY COLUMN a INT;", SqlKind.ModifyColumn)]
    [InlineData("ALTER TABLE T CHANGE a b INT;", SqlKind.ChangeColumn)]
    [InlineData("ALTER TABLE T DROP COLUMN a;", SqlKind.DropColumn)]
    [InlineData("ALTER TABLE T DROP INDEX ix;", SqlKind.DropIndex)]
    [InlineData("CREATE TABLE IF NOT EXISTS T (a INT);", SqlKind.CreateTable)]
    [InlineData("DROP TABLE IF EXISTS T;", SqlKind.DropTable)]
    [InlineData("CREATE UNIQUE INDEX ix ON T (a);", SqlKind.CreateIndex)]
    [InlineData("DROP INDEX ix ON T;", SqlKind.DropIndex)]
    [InlineData("CREATE OR REPLACE VIEW v AS SELECT 1;", SqlKind.CreateRoutine)]
    [InlineData("DROP VIEW IF EXISTS v;", SqlKind.DropRoutine)]
    public void Parser_recognizes_checkable_commands(string sql, SqlKind kind)
    {
        var c = Assert.Single(SqlScriptParser.Parse(sql));
        Assert.Equal(kind, c.Kind);
    }

    [Fact]
    public void Alter_with_several_clauses_becomes_one_command_per_clause()
    {
        var cmds = SqlScriptParser.Parse("/* req */\nALTER TABLE T ADD a INT, ADD b DECIMAL(10,2) DEFAULT 0, DROP COLUMN c;");
        Assert.Equal(new[] { SqlKind.AddColumn, SqlKind.AddColumn, SqlKind.DropColumn }, cmds.Select(c => c.Kind));
        Assert.Equal("DECIMAL(10,2)", cmds[1].Type);
        Assert.Contains("/* req */", cmds[0].Text);
        Assert.Equal("ALTER TABLE T ADD b DECIMAL(10,2) DEFAULT 0;", cmds[1].Text);
    }

    [Fact]
    public void Parser_ignores_semicolons_in_text_and_comments_and_comment_only_chunks()
    {
        var cmds = SqlScriptParser.Parse("-- nada; aqui\nINSERT INTO T VALUES ('a;b'); /* x; */\n-- fim");
        var c = Assert.Single(cmds);
        Assert.Contains("'a;b'", c.Text);
    }

    [Fact]
    public void Parser_handles_DELIMITER_and_keeps_the_procedure_body_together()
    {
        var cmds = SqlScriptParser.Parse(
            "ALTER TABLE T ADD a INT;\nDELIMITER $$\nCREATE PROCEDURE p() BEGIN SELECT 1; SELECT 2; END$$\nDELIMITER ;\nALTER TABLE T ADD b INT;");
        Assert.Equal(new[] { SqlKind.AddColumn, SqlKind.CreateRoutine, SqlKind.AddColumn }, cmds.Select(c => c.Kind));
        Assert.Equal("$$", cmds[1].Delimiter);
        Assert.Null(cmds[0].Delimiter);
        Assert.Equal("PROCEDURE", cmds[1].ObjectType);
        Assert.Equal("p", cmds[1].Name);
        Assert.Contains("SELECT 2;", cmds[1].Text);
        Assert.DoesNotContain("DELIMITER", cmds[1].Text);
    }

    [Fact]
    public void Existing_column_with_same_type_is_Exists_missing_is_Missing_other_size_is_Diverges()
    {
        var schema = Schema(("cadpag", "ctp_valcbs", "decimal(12,2)"), ("DEL_CADPAG", "CTP_VAL_IS", "decimal(10,2)"));
        var check = ScriptChecker.Check(Sample, schema);
        Assert.Equal(new[] { CmdState.Exists, CmdState.Missing, CmdState.Diverges }, check.Commands.Select(c => c.State));
        Assert.Equal("Rodar", check.StatusText);
        Assert.True(check.NeedsRun());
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
        Assert.False(check.NeedsRun());
    }

    [Fact]
    public void Only_divergences_is_Divergente_and_does_not_enter_the_single_file()
    {
        var check = ScriptChecker.Check("ALTER TABLE T ADD A VARCHAR(10);", Schema(("T", "A", "varchar(5)")));
        Assert.Equal("Divergente", check.StatusText);
        Assert.False(check.NeedsRun());
    }

    [Fact]
    public void Statement_that_cannot_be_checked_still_needs_to_run()
    {
        var check = ScriptChecker.Check("UPDATE T SET A = 1;", new DbSchema());
        Assert.Equal("Não verificável", check.StatusText);
        Assert.True(check.NeedsRun());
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

    private static DbSchema Rich()
    {
        var schema = Schema(("T", "a", "int(11)"), ("T", "old", "varchar(10)"), ("U", "x", "varchar(50)"));
        schema.AddIndex("T", "ix_a");
        schema.AddObject("PROCEDURE", "p_ok", "BEGIN SELECT 1; END");
        schema.AddObject("PROCEDURE", "p_old", "BEGIN SELECT 99; END");
        schema.AddObject("VIEW", "v1", null);
        return schema;
    }

    [Theory]
    [InlineData("CREATE TABLE T (a INT);", CmdState.Exists)]
    [InlineData("CREATE TABLE NOVA (a INT);", CmdState.Missing)]
    [InlineData("DROP TABLE IF EXISTS NOVA;", CmdState.Exists)]
    [InlineData("DROP TABLE T;", CmdState.Missing)]
    [InlineData("CREATE INDEX ix_a ON T (a);", CmdState.Exists)]
    [InlineData("CREATE INDEX ix_b ON T (a);", CmdState.Missing)]
    [InlineData("ALTER TABLE T ADD INDEX ix_b (a);", CmdState.Missing)]
    [InlineData("ALTER TABLE T DROP INDEX ix_b;", CmdState.Exists)]
    [InlineData("ALTER TABLE T DROP INDEX ix_a;", CmdState.Missing)]
    [InlineData("ALTER TABLE T MODIFY a INT;", CmdState.Exists)]
    [InlineData("ALTER TABLE T MODIFY a BIGINT;", CmdState.Missing)]
    [InlineData("ALTER TABLE T MODIFY zz INT;", CmdState.Missing)]
    [InlineData("ALTER TABLE T DROP COLUMN zz;", CmdState.Exists)]
    [InlineData("ALTER TABLE T DROP COLUMN old;", CmdState.Missing)]
    [InlineData("ALTER TABLE T CHANGE old novo varchar(10);", CmdState.Missing)]   // ainda tem o nome antigo
    [InlineData("ALTER TABLE U CHANGE velho x varchar(50);", CmdState.Exists)]      // ja renomeada
    [InlineData("ALTER TABLE U CHANGE velho x varchar(20);", CmdState.Diverges)]
    [InlineData("CREATE VIEW v1 AS SELECT 1;", CmdState.Exists)]
    [InlineData("CREATE VIEW v2 AS SELECT 1;", CmdState.Missing)]
    [InlineData("DROP VIEW v1;", CmdState.Missing)]
    public void Checks_each_kind_of_command_against_the_structure(string sql, CmdState expected)
    {
        var check = ScriptChecker.Check(sql, Rich());
        Assert.Equal(expected, Assert.Single(check.Commands).State);
    }

    [Fact]
    public void Procedure_with_same_body_exists_with_other_body_diverges_and_absent_is_missing()
    {
        string P(string name, string body) => $"DELIMITER $$\nCREATE PROCEDURE {name}() {body}$$\nDELIMITER ;";
        var s = Rich();
        Assert.Equal(CmdState.Exists, ScriptChecker.Check(P("p_ok", "BEGIN\n  SELECT   1;\nEND"), s).Commands[0].State);
        Assert.Equal(CmdState.Diverges, ScriptChecker.Check(P("p_old", "BEGIN SELECT 1; END"), s).Commands[0].State);
        Assert.Equal(CmdState.Missing, ScriptChecker.Check(P("p_novo", "BEGIN SELECT 1; END"), s).Commands[0].State);
    }

    [Fact]
    public void Drop_followed_by_the_create_of_the_same_object_follows_the_create()
    {
        var s = Rich();
        // a view existe: o DROP nao pode ir sozinho, senao apagaria o que o CREATE (ja aplicado) deixaria
        var applied = ScriptChecker.Check("DROP VIEW IF EXISTS v1;\nCREATE VIEW v1 AS SELECT 1;", s);
        Assert.Equal(new[] { CmdState.Exists, CmdState.Exists }, applied.Commands.Select(c => c.State));
        Assert.False(applied.NeedsRun());
        var todo = ScriptChecker.Check("DROP VIEW IF EXISTS v2;\nCREATE VIEW v2 AS SELECT 1;", s);
        Assert.Equal(new[] { CmdState.Missing, CmdState.Missing }, todo.Commands.Select(c => c.State));
    }

    private static List<ScriptRow> Rows(params (string Name, string Sql)[] scripts)
    {
        var rows = new List<ScriptRow>();
        var n = 0;
        foreach (var s in scripts)
            rows.Add(new ScriptRow("v" + n++, s.Name, s.Sql.Length, @"C:\x\" + s.Name, null, false));
        return rows;
    }

    [Fact]
    public void Same_command_in_two_scripts_goes_only_once_to_the_single_file()
    {
        var rows = Rows(("SCRIPT_1.sql", "ALTER TABLE X ADD A INT;"), ("SCRIPT_2.sql", "ALTER TABLE X ADD A INT;\nALTER TABLE X ADD B INT;"));
        var texts = new[] { "ALTER TABLE X ADD A INT;", "ALTER TABLE X ADD A INT;\nALTER TABLE X ADD B INT;" };
        for (var i = 0; i < rows.Count; i++) rows[i].Check = ScriptChecker.Check(texts[i], TableX());
        ScriptChecker.MarkRepeated(rows);

        Assert.Null(rows[0].Check!.Commands[0].RepeatedOf);
        Assert.Equal("SCRIPT_1.sql", rows[1].Check!.Commands[0].RepeatedOf);
        Assert.Null(rows[1].Check!.Commands[1].RepeatedOf);
        Assert.Equal("Rodar", rows[1].Status);   // ainda tem o ADD B

        var text = Encoding.Latin1.GetString(ScriptScanner.Combine(rows, new List<string>()));
        Assert.Single(text.Split("\r\n"), line => line == "ALTER TABLE X ADD A INT;");   // so uma linha de comando; a outra ocorrencia e o comentario
        Assert.Contains("ALTER TABLE X ADD B INT;", text);
        Assert.Contains("-- REPETIDO (ja incluido por SCRIPT_1.sql)", text);
    }

    [Fact]
    public void Script_whose_missing_commands_are_all_repeated_does_not_enter_the_file()
    {
        var rows = Rows(("SCRIPT_1.sql", "ALTER TABLE X ADD A INT;"), ("SCRIPT_2.sql", "ALTER TABLE X ADD A INT;"));
        foreach (var r in rows) r.Check = ScriptChecker.Check("ALTER TABLE X ADD A INT;", TableX());
        ScriptChecker.MarkRepeated(rows);
        Assert.Equal("Repetido", rows[1].Status);
        Assert.False(rows[1].NeedsRun());
        Assert.True(rows[0].NeedsRun());
    }

    [Fact]
    public void Unverifiable_commands_go_to_their_own_section_at_the_end_or_are_left_out()
    {
        var sql = "ALTER TABLE X ADD A INT;\nINSERT INTO X VALUES (1);\nALTER TABLE X ADD B INT;";
        var rows = Rows(("SCRIPT_1.sql", sql));
        rows[0].Check = ScriptChecker.Check(sql, TableX());

        var with = Encoding.Latin1.GetString(ScriptScanner.Combine(rows, new List<string>(), includeUnverifiable: true));
        var iSec = with.IndexOf("NAO DA PARA CONFERIR", StringComparison.Ordinal);
        Assert.True(iSec > with.IndexOf("ADD B INT;", StringComparison.Ordinal));      // a secao vem depois dos que faltam
        Assert.True(with.IndexOf("INSERT INTO X", StringComparison.Ordinal) > iSec);    // e o INSERT esta nela

        var without = Encoding.Latin1.GetString(ScriptScanner.Combine(rows, new List<string>(), includeUnverifiable: false));
        Assert.DoesNotContain("INSERT INTO X", without);
        Assert.Contains("1 comando(s) nao verificavel(is) nao incluido(s)", without);
    }

    [Fact]
    public void Script_with_only_unverifiable_commands_needs_to_run_only_when_they_are_included()
    {
        var check = ScriptChecker.Check("UPDATE T SET A = 1;", new DbSchema());
        Assert.True(check.NeedsRun(true));
        Assert.False(check.NeedsRun(false));
    }

    [Fact]
    public void Procedure_is_written_back_with_its_delimiter()
    {
        var sql = "DELIMITER $$\nCREATE PROCEDURE p() BEGIN SELECT 1; END$$\nDELIMITER ;";
        var rows = Rows(("SCRIPT_1.sql", sql));
        rows[0].Check = ScriptChecker.Check(sql, new DbSchema());
        var text = Encoding.Latin1.GetString(ScriptScanner.Combine(rows, new List<string>()));
        Assert.Contains("DELIMITER $$\r\nCREATE PROCEDURE p() BEGIN SELECT 1; END$$\r\nDELIMITER ;", text);
    }

    [Fact]
    public void Last_statement_without_semicolon_gets_one()
    {
        var rows = Rows(("SCRIPT_1.sql", "x"));
        rows[0].Check = ScriptChecker.Check("ALTER TABLE X ADD A INT -- fim", TableX());
        var text = Encoding.Latin1.GetString(ScriptScanner.Combine(rows, new List<string>()));
        Assert.Contains("-- fim\r\n;", text);
    }

    /// <summary>Banco em que a tabela X existe (sem a coluna A/B dos testes): "falta a coluna" de verdade, nao "tabela ausente".</summary>
    private static DbSchema TableX() { var s = new DbSchema(); s.Add("X", "Z", "int"); return s; }

    [Fact]
    public void Column_in_a_table_that_does_not_exist_is_table_absent_and_stays_out_of_the_file()
    {
        var sql = "ALTER TABLE NOVA ADD A INT;\nALTER TABLE X ADD B INT;";
        var rows = Rows(("SCRIPT_1.sql", sql));
        rows[0].Check = ScriptChecker.Check(sql, TableX());
        Assert.Equal("Tabela ausente", rows[0].Check!.Commands[0].StateText);
        Assert.Equal("Falta", rows[0].Check!.Commands[1].StateText);
        Assert.Equal("Rodar", rows[0].Status);   // o ADD B ainda roda
        Assert.Contains("1 faltam", rows[0].Summary);
        Assert.Contains("1 em tabela que não existe no banco", rows[0].Summary);

        var text = Encoding.Latin1.GetString(ScriptScanner.Combine(rows, new List<string>()));
        Assert.DoesNotContain("\r\nALTER TABLE NOVA ADD A INT", text);          // so como comentario
        Assert.Contains("-- ALTER TABLE NOVA ADD A INT", text);
        Assert.Contains("TABELA QUE NAO EXISTE NO BANCO MODELO", text);
        Assert.Contains("ALTER TABLE X ADD B INT;", text);
    }

    [Fact]
    public void Script_with_only_table_absent_commands_does_not_say_run_and_is_not_in_the_file_body()
    {
        var rows = Rows(("SCRIPT_1.sql", "ALTER TABLE NOVA ADD A INT;"));
        rows[0].Check = ScriptChecker.Check("ALTER TABLE NOVA ADD A INT;", TableX());
        Assert.Equal("Tabela ausente", rows[0].Status);
        Assert.False(rows[0].NeedsRun());
    }

    [Fact]
    public void Create_table_earlier_in_the_list_makes_the_column_command_runnable()
    {
        var rows = Rows(("SCRIPT_1.sql", "CREATE TABLE NOVA (ID INT);"), ("SCRIPT_2.sql", "ALTER TABLE NOVA ADD A INT;"));
        rows[0].Check = ScriptChecker.Check("CREATE TABLE NOVA (ID INT);", TableX());
        rows[1].Check = ScriptChecker.Check("ALTER TABLE NOVA ADD A INT;", TableX());
        ScriptChecker.MarkRepeated(rows);
        Assert.Equal("Rodar", rows[1].Status);
        Assert.True(rows[1].NeedsRun());
    }

    [Fact]
    public void Create_table_in_a_later_script_does_not_help_the_earlier_one()
    {
        var rows = Rows(("SCRIPT_1.sql", "ALTER TABLE NOVA ADD A INT;"), ("SCRIPT_2.sql", "CREATE TABLE NOVA (ID INT);"));
        rows[0].Check = ScriptChecker.Check("ALTER TABLE NOVA ADD A INT;", TableX());
        rows[1].Check = ScriptChecker.Check("CREATE TABLE NOVA (ID INT);", TableX());
        ScriptChecker.MarkRepeated(rows);
        Assert.Equal("Tabela ausente", rows[0].Status);
    }
}
