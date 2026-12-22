using System.IO;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class ScriptScannerTests
{
    private static void Put(string root, string rel, string content)
    {
        var p = System.IO.Path.Combine(root, rel);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
    }

    [Theory]
    [InlineData("SCRIPT_2859.SQL", 2859)]
    [InlineData("script_7.sql", 7)]
    [InlineData("ScriptNT.SQL", null)]
    public void Number_comes_from_the_end_of_the_name(string name, int? expected) =>
        Assert.Equal(expected, ScriptScanner.NumberOf(name));

    [Fact]
    public void Lists_only_direct_subfolders()
    {
        using var t = new TempFolder();
        Put(t.Path, @"48.2.30.72\SCRIPTS\a.sql", "x");
        Put(t.Path, @"48.2.30.74\SCRIPTS\a.sql", "x");
        Assert.Equal(new[] { "48.2.30.72", "48.2.30.74" }, ScriptScanner.ListFolders(t.Path));
        Assert.Empty(ScriptScanner.ListFolders(System.IO.Path.Combine(t.Path, "nao-existe")));
    }

    [Fact]
    public void Scans_scripts_folder_and_below_in_number_order_ignoring_case_of_folder()
    {
        using var t = new TempFolder();
        Put(t.Path, @"v1\scripts\SCRIPT_10.SQL", "10");
        Put(t.Path, @"v1\Scripts\sub\SCRIPT_2.sql", "2");
        Put(t.Path, @"v1\SCRIPTS\leia.txt", "nao");
        Put(t.Path, @"v1\OUTRA\SCRIPT_1.sql", "fora");
        var problems = new List<string>();
        var rows = ScriptScanner.Scan(t.Path, new[] { "v1" }, "SCRIPTS", problems);
        Assert.Equal(new[] { "SCRIPT_2.sql", "SCRIPT_10.SQL" }, rows.Select(r => r.Name));
        Assert.Empty(problems);
    }

    [Fact]
    public void Same_name_and_size_is_duplicate_but_different_size_is_not()
    {
        using var t = new TempFolder();
        Put(t.Path, @"v1\SCRIPTS\SCRIPT_5.sql", "abc");
        Put(t.Path, @"v2\SCRIPTS\script_5.sql", "xyz");   // mesmo nome (sem diferenciar caixa) e tamanho
        Put(t.Path, @"v3\SCRIPTS\SCRIPT_5.sql", "abcdef"); // tamanho diferente
        var rows = ScriptScanner.Scan(t.Path, new[] { "v1", "v2", "v3" }, "SCRIPTS", new List<string>());
        Assert.Equal(new[] { false, true, false }, rows.Select(r => r.Duplicate));
        Assert.Equal("Duplicado", rows[1].Status);
    }

    [Fact]
    public void ScriptNT_is_always_ignored()
    {
        using var t = new TempFolder();
        Put(t.Path, @"v1\SCRIPTS\ScriptNT.SQL", "velho");
        Put(t.Path, @"v1\SCRIPTS\sub\scriptnt.sql", "velho");
        Put(t.Path, @"v1\SCRIPTS\SCRIPT_1.sql", "1");
        var rows = ScriptScanner.Scan(t.Path, new[] { "v1" }, "SCRIPTS", new List<string>());
        Assert.Equal(new[] { "SCRIPT_1.sql" }, rows.Select(r => r.Name));
    }

    [Fact]
    public void Folder_without_scripts_subfolder_is_reported()
    {
        using var t = new TempFolder();
        Directory.CreateDirectory(System.IO.Path.Combine(t.Path, "v1"));
        var problems = new List<string>();
        Assert.Empty(ScriptScanner.Scan(t.Path, new[] { "v1" }, "SCRIPTS", problems));
        Assert.Single(problems);
    }

    [Fact]
    public void Empty_subfolder_scans_the_version_folder_itself()
    {
        using var t = new TempFolder();
        Put(t.Path, @"v1\SCRIPT_1.sql", "1");
        Assert.Single(ScriptScanner.Scan(t.Path, new[] { "v1" }, "", new List<string>()));
    }

    [Fact]
    public void Combine_skips_duplicates_and_keeps_bytes()
    {
        using var t = new TempFolder();
        File.WriteAllBytes(System.IO.Path.Combine(Directory.CreateDirectory(System.IO.Path.Combine(t.Path, "v1", "SCRIPTS")).FullName, "SCRIPT_1.sql"),
            new byte[] { 0xEF, 0xBB, 0xBF, 0x61, 0xE7 });   // BOM + "a" + 0xE7 (ç em ANSI)
        Put(t.Path, @"v2\SCRIPTS\SCRIPT_1.sql", "12345");    // tamanho igual (5 bytes) -> duplicado
        var rows = ScriptScanner.Scan(t.Path, new[] { "v1", "v2" }, "SCRIPTS", new List<string>());
        var data = ScriptScanner.Combine(rows, new List<string>());
        Assert.Contains((byte)0xE7, data);
        Assert.DoesNotContain((byte)'1', data.Skip(40));
        Assert.DoesNotContain((byte)0xBB, data);   // o BOM do script some
    }

    [Fact]
    public void Csv_quotes_and_marks_status()
    {
        var rows = new[] { new ScriptRow("v1", "a\"b.sql", 3, @"C:\x\a.sql", null, false) };
        var csv = ScriptScanner.ToCsv(rows);
        Assert.Contains("Rodar;\"v1\";\"a\"\"b.sql\";3;", csv);
    }
}
