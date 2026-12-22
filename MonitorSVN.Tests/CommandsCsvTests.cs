using System.IO;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class CommandsCsvTests
{
    private static DbSchema Schema()
    {
        var s = new DbSchema();
        s.Add("CADPAG", "CTP_VALCBS", "double");
        s.Add("CADPAG", "OK", "decimal(12,2)");
        return s;
    }

    private static ScriptRow Row(string name, string sql, DbSchema schema)
    {
        var row = new ScriptRow("48.2.30.72", name, sql.Length, @"C:\x\" + name, 2856, false);
        row.Check = ScriptChecker.Check(sql, schema);
        return row;
    }

    [Fact]
    public void Each_column_command_carries_object_expected_and_actual_type()
    {
        var c = Row("SCRIPT_2856.SQL", "ALTER TABLE CADPAG ADD CTP_VALCBS FLOAT;", Schema()).Check!.Commands.Single();
        Assert.Equal("CADPAG.CTP_VALCBS", c.Object);
        Assert.Equal("FLOAT", c.Expected);
        Assert.Equal("double", c.Actual);
        Assert.Equal(CmdState.Diverges, c.State);
    }

    [Fact]
    public void Missing_column_has_no_actual_type_and_other_commands_have_no_types()
    {
        var check = ScriptChecker.Check("ALTER TABLE CADPAG ADD NOVA INT;\nUPDATE T SET A = 1;", Schema());
        Assert.Equal("", check.Commands[0].Actual);
        Assert.Equal("INT", check.Commands[0].Expected);
        Assert.Equal("", check.Commands[1].Object);
    }

    [Fact]
    public void Csv_has_one_line_per_command_with_status_types_and_quoted_text()
    {
        var csv = ScriptScanner.ToCommandsCsv(new[]
        {
            Row("SCRIPT_2856.SQL", "ALTER TABLE CADPAG ADD CTP_VALCBS FLOAT;\nALTER TABLE CADPAG ADD OK DECIMAL(12,2);", Schema())
        });
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);   // cabecalho + 2 comandos
        Assert.StartsWith("Situação do script;Versão;Script;Situação do comando;Comando;Objeto;Tipo pedido;Tipo no banco;Detalhe;Repetido em", lines[0]);
        Assert.Contains("Divergente;\"48.2.30.72\";\"SCRIPT_2856.SQL\";Diverge;", lines[1]);
        Assert.Contains("\"CADPAG.CTP_VALCBS\";\"FLOAT\";\"double\"", lines[1]);
        Assert.Contains(";Já existe;", lines[2]);
    }

    [Fact]
    public void Csv_skips_duplicates_and_scripts_that_were_not_compared()
    {
        var dup = new ScriptRow("v", "SCRIPT_1.sql", 1, @"C:\x\1", 1, true);
        var notCompared = new ScriptRow("v", "SCRIPT_2.sql", 1, @"C:\x\2", 2, false);
        var csv = ScriptScanner.ToCommandsCsv(new[] { dup, notCompared });
        Assert.Single(csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries));   // so o cabecalho
    }

    [Fact]
    public void Quotes_and_line_breaks_inside_a_cell_do_not_break_the_csv()
    {
        var csv = ScriptScanner.ToCommandsCsv(new[] { Row("a\"b.sql", "UPDATE T SET A = 'x\ny';", Schema()) });
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Contains("\"a\"\"b.sql\"", lines[1]);
    }

    [Fact]
    public void Scan_reads_sizes_from_the_listing_and_still_skips_ScriptNT()
    {
        using var t = new TempFolder();
        var dir = Directory.CreateDirectory(System.IO.Path.Combine(t.Path, "v1", "SCRIPTS", "sub")).FullName;
        File.WriteAllText(System.IO.Path.Combine(dir, "SCRIPT_7.sql"), "12345");
        File.WriteAllText(System.IO.Path.Combine(dir, "ScriptNT.SQL"), "x");
        var rows = ScriptScanner.Scan(t.Path, new[] { "v1" }, "SCRIPTS", new List<string>());
        var r = Assert.Single(rows);
        Assert.Equal((7, 5L), (r.Number, r.Size));
    }

    [Fact]
    public void Scan_can_be_cancelled_while_listing()
    {
        using var t = new TempFolder();
        var dir = Directory.CreateDirectory(System.IO.Path.Combine(t.Path, "v1", "SCRIPTS")).FullName;
        File.WriteAllText(System.IO.Path.Combine(dir, "SCRIPT_1.sql"), "1");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => ScriptScanner.Scan(t.Path, new[] { "v1" }, "SCRIPTS", new List<string>(), cts.Token));
    }
}
