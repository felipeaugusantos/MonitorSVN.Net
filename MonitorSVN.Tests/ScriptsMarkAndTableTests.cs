using System.IO;
using System.Text;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class CreateTableColumnsTests
{
    private static DbSchema Schema(params (string T, string C, string Type)[] cols)
    {
        var s = new DbSchema();
        foreach (var c in cols) s.Add(c.T, c.C, c.Type);
        return s;
    }

    [Fact]
    public void Parser_reads_the_columns_and_skips_keys_and_constraints()
    {
        var c = Assert.Single(SqlScriptParser.Parse(@"CREATE TABLE IF NOT EXISTS `PEDIDO` (
            `ID` INT NOT NULL AUTO_INCREMENT,
            NOME VARCHAR(50) DEFAULT 'a,b',
            VALOR DECIMAL(12, 2),
            PRIMARY KEY (ID),
            KEY ix_nome (NOME),
            CONSTRAINT fk FOREIGN KEY (ID) REFERENCES OUTRA(ID)
        ) ENGINE=InnoDB;"));
        Assert.Equal(SqlKind.CreateTable, c.Kind);
        Assert.Equal(new[] { "ID", "NOME", "VALOR" }, c.Columns.Select(x => x.Name));
        Assert.Equal("DECIMAL(12, 2)", c.Columns[2].Type);
    }

    [Fact]
    public void Create_table_like_has_no_columns_to_compare()
    {
        var c = Assert.Single(SqlScriptParser.Parse("CREATE TABLE B LIKE A;"));
        Assert.Empty(c.Columns);
        Assert.Equal(CmdState.Exists, ScriptChecker.Check("CREATE TABLE B LIKE A;", Schema(("B", "x", "int"))).Commands[0].State);
    }

    [Fact]
    public void Existing_table_with_all_the_columns_is_Exists()
    {
        var s = Schema(("T", "a", "int(11)"), ("T", "b", "varchar(20)"), ("T", "extra", "text"));
        var r = ScriptChecker.Check("CREATE TABLE T (a INT, b VARCHAR(20));", s).Commands[0];
        Assert.Equal(CmdState.Exists, r.State);
    }

    [Fact]
    public void Existing_table_missing_a_column_or_with_other_type_is_Diverges_and_names_them()
    {
        var s = Schema(("T", "a", "int(11)"), ("T", "b", "varchar(10)"));
        var r = ScriptChecker.Check("CREATE TABLE T (a INT, b VARCHAR(20), c DATE);", s).Commands[0];
        Assert.Equal(CmdState.Diverges, r.State);
        Assert.Contains("faltam as colunas c", r.Detail);
        Assert.Contains("b (banco: varchar(10); script: VARCHAR(20))", r.Detail);
        Assert.False(ScriptChecker.Check("CREATE TABLE T (a INT, b VARCHAR(20), c DATE);", s).NeedsRun());
    }

    [Fact]
    public void Table_that_does_not_exist_is_still_Missing()
    {
        var r = ScriptChecker.Check("CREATE TABLE NOVA (a INT);", new DbSchema()).Commands[0];
        Assert.Equal(CmdState.Missing, r.State);
    }
}

public class ScriptsRunStoreTests
{
    private static ScriptRow Row(string name, long size, bool dup = false) => new("v1", name, size, @"C:\x\" + name, null, dup);

    [Fact]
    public void Mark_is_remembered_across_instances_and_is_per_server_database_name_and_size()
    {
        using var t = new TempFolder();
        var store = new ScriptsRunStore(t.Path);
        store.Mark("10.0.0.1:3306", "modelo", new[] { Row("SCRIPT_1.sql", 10) }, new DateTime(2026, 12, 22, 14, 0, 0));

        var again = new ScriptsRunStore(t.Path);
        Assert.NotNull(again.Find("10.0.0.1:3306", "MODELO", "script_1.SQL", 10));   // sem diferenciar maiuscula
        Assert.Null(again.Find("10.0.0.1:3306", "modelo", "SCRIPT_1.sql", 11));      // outro tamanho = outro script
        Assert.Null(again.Find("10.0.0.1:3306", "outro", "SCRIPT_1.sql", 10));       // outro banco
        Assert.Null(again.Find("10.0.0.2:3306", "modelo", "SCRIPT_1.sql", 10));      // outro servidor
    }

    [Fact]
    public void Marking_twice_does_not_duplicate_and_Unmark_removes()
    {
        using var t = new TempFolder();
        var store = new ScriptsRunStore(t.Path);
        var r = Row("SCRIPT_1.sql", 10);
        store.Mark("s", "db", new[] { r }, DateTime.Now);
        store.Mark("s", "db", new[] { r }, DateTime.Now);
        Assert.Single(store.Entries);
        store.Unmark("s", "db", r);
        Assert.Empty(new ScriptsRunStore(t.Path).Entries);
    }

    [Fact]
    public void Apply_marks_the_rows_and_a_marked_script_no_longer_needs_to_run()
    {
        using var t = new TempFolder();
        var store = new ScriptsRunStore(t.Path);
        var done = Row("SCRIPT_1.sql", 10);
        var todo = Row("SCRIPT_2.sql", 20);
        store.Mark("s", "db", new[] { done }, new DateTime(2026, 12, 22, 9, 30, 0));

        var rows = new List<ScriptRow> { Row("SCRIPT_1.sql", 10), todo };
        store.Apply("s", "db", rows);
        Assert.Equal("Já rodado", rows[0].Status);
        Assert.False(rows[0].NeedsRun());
        Assert.Contains("22/12/2026 09:30", rows[0].Summary);
        Assert.True(rows[1].NeedsRun());
        Assert.Equal("Rodar", rows[1].Status);
    }

    [Fact]
    public void Corrupted_file_is_ignored_instead_of_breaking_the_screen()
    {
        using var t = new TempFolder();
        File.WriteAllText(System.IO.Path.Combine(t.Path, ScriptsRunStore.FileName), "{ isto nao e json");
        Assert.Empty(new ScriptsRunStore(t.Path).Entries);
    }

    [Fact]
    public void Marked_script_does_not_take_the_place_of_another_in_repeated_detection()
    {
        DbSchema Sx() { var s = new DbSchema(); s.Add("X", "Z", "int"); return s; }
        var a = Row("SCRIPT_1.sql", 10);
        var b = Row("SCRIPT_2.sql", 12);
        a.Check = ScriptChecker.Check("ALTER TABLE X ADD A INT;", Sx());
        b.Check = ScriptChecker.Check("ALTER TABLE X ADD A INT;", Sx());
        a.RunMark = new RunEntry("s", "db", a.Name, a.Size, DateTime.Now);
        ScriptChecker.MarkRepeated(new[] { a, b });
        Assert.Null(b.Check!.Commands[0].RepeatedOf);   // o primeiro ja foi rodado: este ainda precisa entrar
        Assert.True(b.NeedsRun());
    }
}

public class UseDatabaseHeaderTests
{
    private static List<ScriptRow> OneScript(string sql)
    {
        var row = new ScriptRow("v1", "SCRIPT_1.sql", sql.Length, @"C:\x\SCRIPT_1.sql", null, false);
        row.Check = ScriptChecker.Check(sql, new DbSchema());
        return new List<ScriptRow> { row };
    }

    [Fact]
    public void File_opens_with_USE_of_the_chosen_database()
    {
        var text = Encoding.Latin1.GetString(ScriptScanner.Combine(OneScript("ALTER TABLE X ADD A INT;"), new List<string>(), true, "modelo_379"));
        Assert.StartsWith("-- Banco modelo: modelo_379\r\nUSE `modelo_379`;\r\n", text);
    }

    [Fact]
    public void Backticks_in_the_database_name_are_escaped()
    {
        var text = Encoding.Latin1.GetString(ScriptScanner.Combine(OneScript("ALTER TABLE X ADD A INT;"), new List<string>(), true, "a`b"));
        Assert.Contains("USE `a``b`;", text);
    }

    [Fact]
    public void No_USE_without_a_database_or_when_nothing_needs_to_run()
    {
        var rows = OneScript("ALTER TABLE X ADD A INT;");
        Assert.DoesNotContain("USE", Encoding.Latin1.GetString(ScriptScanner.Combine(rows, new List<string>())));
        rows[0].RunMark = new RunEntry("s", "db", "SCRIPT_1.sql", 1, DateTime.Now);
        Assert.Empty(ScriptScanner.Combine(rows, new List<string>(), true, "db"));
    }
}
