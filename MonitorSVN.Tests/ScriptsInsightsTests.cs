using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class ScriptsInsightsTests
{
    private static DbSchema Db(string table, string column, string type, bool nullable = true, string? def = null)
    {
        var s = new DbSchema();
        s.Add(table, column, type);
        s.AddMeta(table, column, nullable, def);
        return s;
    }

    [Theory]
    [InlineData(@"\\srv\Modem\VERSOES\379_Versoes\379.48.02\379.48.2.30", "48.2.30.72", "BANCO_AUTCOM_379_48_02_30_72")]
    [InlineData(@"\\srv\x\379.48.2.30\", "48.2.30.74.150.45", "BANCO_AUTCOM_379_48_02_30_74_150_45")]
    public void Database_is_suggested_from_the_version_name_when_it_exists(string root, string version, string expected)
    {
        var dbs = new[] { "BANCO_APP_GESTOR", expected.ToLowerInvariant(), "BANCO_AUTCOM_379_48_02_30_72_115" };
        Assert.Equal(expected.ToLowerInvariant(), ScriptScanner.SuggestDatabase(root, version, dbs));
    }

    [Fact]
    public void No_suggestion_when_the_database_does_not_exist_or_the_name_is_not_a_version()
    {
        var dbs = new[] { "BANCO_AUTCOM_379_48_02_30_72_115" };
        Assert.Null(ScriptScanner.SuggestDatabase(@"C:\x\379.48.2.30", "48.2.30.72", dbs));          // so existe o _115
        Assert.Null(ScriptScanner.SuggestDatabase(@"C:\x\379.48.2.30", "Versões Descontinuada", dbs));
        Assert.Null(ScriptScanner.SuggestDatabase(@"C:\x\VERSOES", "48.2.30.72", dbs));            // a raiz nao diz o produto
    }

    [Fact]
    public void Null_and_default_are_only_compared_when_asked()
    {
        var sql = "ALTER TABLE T ADD A DECIMAL(12,2) NOT NULL DEFAULT 0;";
        var db = Db("T", "A", "decimal(12,2)", nullable: true, def: null);
        Assert.Equal(CmdState.Exists, ScriptChecker.Check(sql, db).Commands[0].State);

        var strict = ScriptChecker.Check(sql, db, strictAttrs: true).Commands[0];
        Assert.Equal(CmdState.Diverges, strict.State);
        Assert.Equal("NULL / DEFAULT", strict.DivergenceKind);
        Assert.Contains("NOT NULL", strict.Detail);
        Assert.Contains("DEFAULT", strict.Detail);
        Assert.Single(strict.Suggestions);
    }

    [Theory]
    [InlineData("ALTER TABLE T ADD A DECIMAL(12,2) DEFAULT 0;", true, "0.00")]          // 0 == 0.00
    [InlineData("ALTER TABLE T ADD A DECIMAL(12,2) NULL DEFAULT NULL;", true, null)]
    [InlineData("ALTER TABLE T ADD A DECIMAL(12,2);", true, null)]                       // sem DEFAULT no script: nao compara o default
    [InlineData("ALTER TABLE T ADD A DECIMAL(12,2) DEFAULT '0';", true, "0")]
    public void Matching_null_and_default_stay_as_exists(string sql, bool nullable, string? def)
    {
        Assert.Equal(CmdState.Exists, ScriptChecker.Check(sql, Db("T", "A", "decimal(12,2)", nullable, def), strictAttrs: true).Commands[0].State);
    }

    [Fact]
    public void Quoted_string_default_matches_and_not_null_is_read_from_the_script()
    {
        var sql = "ALTER TABLE T ADD A VARCHAR(5) NOT NULL DEFAULT 'N' COMMENT 'NOT NULL DEFAULT x';";
        Assert.Equal(CmdState.Exists, ScriptChecker.Check(sql, Db("T", "A", "varchar(5)", nullable: false, def: "N"), strictAttrs: true).Commands[0].State);
        Assert.Equal(CmdState.Diverges, ScriptChecker.Check(sql, Db("T", "A", "varchar(5)", nullable: false, def: "S"), strictAttrs: true).Commands[0].State);
    }

    [Fact]
    public void Modify_with_different_null_still_needs_to_run()
    {
        var c = ScriptChecker.Check("ALTER TABLE T MODIFY A INT NOT NULL DEFAULT 0;", Db("T", "A", "int(11)", true, null), strictAttrs: true).Commands[0];
        Assert.Equal(CmdState.Missing, c.State);
        Assert.True(c.PendingMissing);
    }

    [Theory]
    [InlineData("ALTER TABLE T ADD A DECIMAL(12,2);", "decimal(10,2)", "Tamanho / precisão")]
    [InlineData("ALTER TABLE T ADD A DECIMAL(12,2);", "varchar(10)", "Tipo diferente")]
    [InlineData("ALTER TABLE T ADD A INT UNSIGNED;", "int(10)", "Sinal (unsigned)")]
    public void Divergence_kind_tells_type_size_and_sign_apart(string sql, string actual, string kind)
    {
        var c = ScriptChecker.Check(sql, Db("T", "A", actual)).Commands[0];
        Assert.Equal(CmdState.Diverges, c.State);
        Assert.Equal(kind, c.DivergenceKind);
    }

    [Fact]
    public void Detail_shows_what_the_script_asks_and_what_the_database_has()
    {
        var check = ScriptChecker.Check("ALTER TABLE T ADD A DECIMAL(12,2);", Db("T", "A", "decimal(10,2)"));
        var text = ScriptChecker.Describe(check);
        Assert.Contains("Pede: DECIMAL(12,2)", text);
        Assert.Contains("Tem: decimal(10,2)", text);
        Assert.Contains("Divergência: Tamanho / precisão", text);
    }

    [Fact]
    public void Missing_tables_are_grouped_with_the_script_that_creates_them()
    {
        var db = Db("EXISTE", "X", "int");
        ScriptRow Row(string name, string sql, string version = "v1")
        {
            var r = new ScriptRow(version, name, sql.Length, @"C:\x\" + name, null, false) { Database = "BD" };
            r.Check = ScriptChecker.Check(sql, db);
            return r;
        }
        var rows = new List<ScriptRow>
        {
            Row("SCRIPT_1.sql", "ALTER TABLE CUSEMP ADD A INT;\nALTER TABLE CUSEMP ADD B INT;"),
            Row("SCRIPT_2.sql", "ALTER TABLE CUSEMP ADD C INT;\nALTER TABLE OUTRA ADD A INT;"),
            Row("SCRIPT_3.sql", "CREATE TABLE CUSEMP (ID INT);")
        };
        ScriptChecker.MarkRepeated(rows);
        var list = ScriptChecker.MissingTables(rows);
        Assert.Equal(new[] { "CUSEMP", "OUTRA" }, list.Select(m => m.Table));
        Assert.Equal(3, list[0].Commands);
        Assert.Equal(2, list[0].Scripts.Count);
        Assert.Equal("SCRIPT_3.sql", list[0].CreatedBy);
        Assert.Null(list[1].CreatedBy);
        var text = ScriptChecker.DescribeMissingTables(list);
        Assert.Contains("CUSEMP: 3 comando(s) em 2 script(s)", text);
        Assert.Contains("Nenhum script da lista cria essa tabela", text);
    }

    [Fact]
    public void Csv_has_the_database_and_divergence_columns()
    {
        var r = new ScriptRow("v1", "S.sql", 5, @"C:\x\S.sql", null, false) { Database = "BD" };
        r.Check = ScriptChecker.Check("ALTER TABLE T ADD A DECIMAL(12,2);", Db("T", "A", "decimal(10,2)"));
        var cmd = ScriptScanner.ToCommandsCsv(new[] { r });
        Assert.Contains("Divergência;Banco", cmd);
        Assert.Contains("\"Tamanho / precisão\";\"BD\"", cmd);
        Assert.EndsWith("\"BD\"\r\n", ScriptScanner.ToCsv(new[] { r }));
    }
}
