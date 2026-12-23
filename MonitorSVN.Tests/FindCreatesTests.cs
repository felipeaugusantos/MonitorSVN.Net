using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class FindCreatesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "fc_" + Guid.NewGuid().ToString("N"));

    public FindCreatesTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private void Script(string version, string name, string text)
    {
        var dir = Path.Combine(_root, version, "SCRIPTS");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, name), text);
    }

    [Fact]
    public void Finds_the_create_in_any_version_and_prefers_the_latest_script()
    {
        Script("48.2.30.68", "SCRIPT_100.SQL", "CREATE TABLE SELCON (A INT);");
        Script("48.2.30.72", "SCRIPT_200.SQL", "-- x\nCREATE TABLE `SELCON` (A INT, B INT);\nALTER TABLE OUTRA ADD C INT;");
        Script("48.2.30.72", "SCRIPT_300.SQL", "CREATE TABLE OUTRA (X INT);");
        var problems = new List<string>();
        var found = ScriptScanner.FindCreates(_root, "SCRIPTS", new[] { "selcon" }, problems);
        Assert.Equal(2, found.Count);
        Assert.Equal("SCRIPT_200.SQL", found[0].Script);
        Assert.Contains("B INT", found[0].Text);
        Assert.Empty(problems);
    }

    [Fact]
    public void Text_lists_the_create_and_says_when_none_exists()
    {
        Script("v1", "SCRIPT_1.SQL", "CREATE TABLE SELCON (A INT)");
        var found = ScriptScanner.FindCreates(_root, "SCRIPTS", new[] { "SELCON", "FALTA" }, new List<string>());
        var missing = new List<MissingTable>
        {
            new("db", "SELCON", 3, new List<string> { "SCRIPT_9.SQL" }, null),
            new("db", "FALTA", 1, new List<string> { "SCRIPT_9.SQL" }, null)
        };
        var text = ScriptScanner.DescribeCreates(missing, found);
        Assert.Contains("CREATE TABLE SELCON (A INT);", text);
        Assert.Contains("Nenhum script de nenhuma versão tem CREATE TABLE desta tabela", text);
        Assert.Contains("achado para 1", text);
    }
}

public class MissingReportTests
{
    private static MissingTable T(string name) => new("db", name, 2, new List<string> { "SCRIPT_1.SQL" }, null);

    [Fact]
    public void Report_says_where_the_create_is_even_outside_the_scan()
    {
        var creates = new List<TableCreate> { new("SELCON", "48.2.30.68", "SCRIPT_100.SQL", 100, "p", "CREATE TABLE SELCON (A INT)") };
        var text = ScriptChecker.DescribeMissingTables(new[] { T("SELCON"), T("NADA") }, creates);
        Assert.Contains("O CREATE TABLE está em SCRIPT_100.SQL (versão 48.2.30.68), fora desta varredura", text);
        Assert.Contains("Nenhum script de nenhuma versão da pasta cria essa tabela", text);
    }

    [Fact]
    public void History_tables_go_to_their_own_section_in_both_texts()
    {
        var list = new[] { T("DEL_JOT_CADJOT"), T("CADX"), T("MZI_CADMZI_DEL") };
        var text = ScriptChecker.DescribeMissingTables(list, new List<TableCreate>());
        Assert.Contains("1 comum(ns) e 2 provável(is) de histórico", text);
        Assert.True(text.IndexOf("CADX") < text.IndexOf("Prováveis tabelas de histórico"));
        Assert.True(text.IndexOf("Prováveis tabelas de histórico") < text.IndexOf("DEL_JOT_CADJOT"));
        var create = ScriptScanner.DescribeCreates(list, new List<TableCreate>());
        Assert.True(create.IndexOf("===== CADX") < create.IndexOf("PROVÁVEIS TABELAS DE HISTÓRICO"));
        Assert.True(create.IndexOf("PROVÁVEIS TABELAS DE HISTÓRICO") < create.IndexOf("===== DEL_JOT_CADJOT"));
        Assert.False(MissingTable.IsHistoryName("DELTA"));
    }
}
