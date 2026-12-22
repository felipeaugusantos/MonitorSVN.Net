using System.IO;
using System.Text;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class ScriptEncodingTests
{
    private const string Proc = "DELIMITER $$\nCREATE PROCEDURE p_acao() BEGIN SELECT 'ação'; END$$\nDELIMITER ;\n";

    private static DbSchema SchemaWithProc()
    {
        var s = new DbSchema();
        s.AddObject("PROCEDURE", "p_acao", "BEGIN SELECT 'ação'; END");   // o banco devolve o texto certo, com acento
        return s;
    }

    private static ScriptRow Write(TempFolder t, byte[] bytes)
    {
        var dir = Directory.CreateDirectory(System.IO.Path.Combine(t.Path, "v1", "SCRIPTS")).FullName;
        var file = System.IO.Path.Combine(dir, "SCRIPT_1.sql");
        File.WriteAllBytes(file, bytes);
        return ScriptScanner.Scan(t.Path, new[] { "v1" }, "SCRIPTS", new List<string>()).Single();
    }

    [Fact]
    public void Detects_utf8_with_and_without_bom_and_ansi()
    {
        Assert.Equal(65001, ScriptScanner.DetectEncoding(new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes("ação")).ToArray()).CodePage);
        Assert.Equal(65001, ScriptScanner.DetectEncoding(Encoding.UTF8.GetBytes("ação")).CodePage);
        Assert.Equal(28591, ScriptScanner.DetectEncoding(Encoding.Latin1.GetBytes("ação")).CodePage);   // ANSI: bytes invalidos em UTF-8
        Assert.Equal(28591, ScriptScanner.DetectEncoding(Encoding.ASCII.GetBytes("abc")).CodePage);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Utf8_script_with_accents_matches_the_procedure_in_the_database(bool bom)
    {
        using var t = new TempFolder();
        var bytes = new UTF8Encoding(bom).GetPreamble().Concat(Encoding.UTF8.GetBytes(Proc)).ToArray();
        var row = Write(t, bytes);
        row.Check = ScriptChecker.Check(row.ReadText(), SchemaWithProc());
        Assert.Equal(CmdState.Exists, row.Check.Commands.Single().State);   // antes: "aÃ§Ã£o" nao batia e virava Diverge
    }

    [Fact]
    public void Ansi_script_with_accents_still_matches()
    {
        using var t = new TempFolder();
        var row = Write(t, Encoding.Latin1.GetBytes(Proc));
        row.Check = ScriptChecker.Check(row.ReadText(), SchemaWithProc());
        Assert.Equal(CmdState.Exists, row.Check.Commands.Single().State);
    }

    [Fact]
    public void Utf8_command_is_written_back_as_utf8_and_ansi_as_ansi()
    {
        using var t = new TempFolder();
        var sql = "UPDATE T SET N = 'ação';\n";
        var utf = Write(t, Encoding.UTF8.GetBytes(sql));
        utf.Check = ScriptChecker.Check(utf.ReadText(), new DbSchema());
        var outUtf = ScriptScanner.Combine(new[] { utf }, new List<string>());
        Assert.Contains((byte)0xC3, outUtf);                 // "ç" em UTF-8 = C3 A7
        Assert.DoesNotContain("Ã", Encoding.UTF8.GetString(outUtf));

        using var t2 = new TempFolder();
        var ansi = Write(t2, Encoding.Latin1.GetBytes(sql));
        ansi.Check = ScriptChecker.Check(ansi.ReadText(), new DbSchema());
        var outAnsi = ScriptScanner.Combine(new[] { ansi }, new List<string>());
        Assert.Contains((byte)0xE7, outAnsi);                // "ç" em ANSI = E7
        Assert.DoesNotContain((byte)0xC3, outAnsi);
    }

    [Fact]
    public void Comments_written_by_the_app_are_ascii_so_they_fit_any_file_encoding()
    {
        Assert.Equal("A tabela X nao existe", ScriptScanner.Ascii("A tabela X não existe"));
        var row = new ScriptRow("versão", "SCRIPT_1.sql", 1, @"C:\x\SCRIPT_1.sql", null, false);
        var schema = new DbSchema();
        schema.Add("T", "a", "varchar(5)");
        row.Check = ScriptChecker.Check("ALTER TABLE T ADD a VARCHAR(10);", schema);
        var bytes = ScriptScanner.Combine(new[] { row }, new List<string>(), true, null, includeSuggestions: true);
        Assert.All(bytes, b => Assert.True(b < 0x80));
    }
}

public class SuggestionTests
{
    private static ScriptRow Row(string sql, DbSchema schema)
    {
        var row = new ScriptRow("v1", "SCRIPT_1.sql", sql.Length, @"C:\x\SCRIPT_1.sql", null, false);
        row.Check = ScriptChecker.Check(sql, schema);
        return row;
    }

    private static string Text(byte[] b) => Encoding.Latin1.GetString(b);

    [Fact]
    public void Divergent_column_suggests_MODIFY_with_the_full_definition_of_the_script()
    {
        var schema = new DbSchema();
        schema.Add("CADPAG", "CTP_VALCBS", "decimal(10,2)");
        var row = Row("ALTER TABLE CADPAG ADD COLUMN CTP_VALCBS DECIMAL(12,2) DEFAULT 0;", schema);
        var sg = Assert.Single(row.Check!.Commands.Single().Suggestions);
        Assert.Equal("ALTER TABLE CADPAG MODIFY COLUMN CTP_VALCBS DECIMAL(12,2) DEFAULT 0;", sg.Text);
        Assert.True(row.HasSuggestions);
    }

    [Fact]
    public void Suggestions_only_go_to_the_file_when_asked_and_after_the_review_warning()
    {
        var schema = new DbSchema();
        schema.Add("T", "a", "varchar(5)");
        var row = Row("ALTER TABLE T ADD a VARCHAR(10);", schema);

        var without = Text(ScriptScanner.Combine(new[] { row }, new List<string>(), true, "db"));
        Assert.DoesNotContain("MODIFY", without);
        Assert.Empty(ScriptScanner.Combine(new[] { row }, new List<string>()));   // nada a rodar: arquivo vazio

        var with = Text(ScriptScanner.Combine(new[] { row }, new List<string>(), true, "db", includeSuggestions: true));
        Assert.StartsWith("-- Banco modelo: db\r\nUSE `db`;", with);
        Assert.Contains("SUGESTOES PARA O QUE DIVERGE", with);
        Assert.Contains("ALTER TABLE T MODIFY COLUMN a VARCHAR(10);", with);
    }

    [Fact]
    public void Existing_table_with_missing_and_different_columns_suggests_ADD_and_MODIFY()
    {
        var schema = new DbSchema();
        schema.Add("T", "a", "int(11)");
        schema.Add("T", "b", "varchar(10)");
        var row = Row("CREATE TABLE T (a INT, b VARCHAR(20) NOT NULL, c DATE DEFAULT NULL);", schema);
        var sgs = row.Check!.Commands.Single().Suggestions.Select(s => s.Text).ToList();
        Assert.Equal(new[] { "ALTER TABLE T MODIFY COLUMN b VARCHAR(20) NOT NULL;", "ALTER TABLE T ADD COLUMN c DATE DEFAULT NULL;" }, sgs);
    }

    [Fact]
    public void Divergent_procedure_suggests_DROP_then_CREATE_with_its_delimiter()
    {
        var schema = new DbSchema();
        schema.AddObject("PROCEDURE", "p", "BEGIN SELECT 99; END");
        var row = Row("DELIMITER $$\nCREATE PROCEDURE p() BEGIN SELECT 1; END$$\nDELIMITER ;", schema);
        var text = Text(ScriptScanner.Combine(new[] { row }, new List<string>(), true, null, includeSuggestions: true));
        Assert.Contains("DROP PROCEDURE IF EXISTS p;", text);
        Assert.Contains("DELIMITER $$\r\nCREATE PROCEDURE p() BEGIN SELECT 1; END$$\r\nDELIMITER ;", text);
        Assert.True(text.IndexOf("DROP PROCEDURE", StringComparison.Ordinal) < text.IndexOf("CREATE PROCEDURE", StringComparison.Ordinal));
    }

    [Fact]
    public void Same_suggestion_in_two_scripts_is_written_once_and_marked_scripts_get_none()
    {
        var schema = new DbSchema();
        schema.Add("T", "a", "varchar(5)");
        var a = Row("ALTER TABLE T ADD a VARCHAR(10);", schema);
        var b = Row("ALTER TABLE T ADD a VARCHAR(10);", schema);
        var text = Text(ScriptScanner.Combine(new[] { a, b }, new List<string>(), true, null, includeSuggestions: true));
        Assert.Equal(1, text.Split("MODIFY COLUMN a VARCHAR(10);").Length - 1);

        a.RunMark = new RunEntry("s", "db", a.Name, a.Size, DateTime.Now);
        b.RunMark = new RunEntry("s", "db", b.Name, b.Size, DateTime.Now);
        Assert.Empty(ScriptScanner.Combine(new[] { a, b }, new List<string>(), true, null, includeSuggestions: true));
    }

    [Fact]
    public void Describe_lists_the_suggestion_under_the_command()
    {
        var schema = new DbSchema();
        schema.Add("T", "a", "varchar(5)");
        var text = ScriptChecker.Describe(Row("ALTER TABLE T ADD a VARCHAR(10);", schema).Check!);
        Assert.Contains("Sugestão (revise): ALTER TABLE T MODIFY COLUMN a VARCHAR(10);", text);
    }
}
