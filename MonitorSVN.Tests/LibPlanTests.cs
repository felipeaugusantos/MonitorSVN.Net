using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class LibPlanTests
{
    [Fact]
    public void Templates_are_grouped_by_family_only_when_it_helps()
    {
        var g = LibPlan.GroupTemplates(new[] { "_74_Modelo", "_75_Modelo", "_74_Boleto", "_75_Boleto" });
        Assert.Equal(new[] { "Boleto", "Modelo" }, g.Select(x => x.Name));
        Assert.Equal(2, g[0].Items.Count);
        Assert.Single(LibPlan.GroupTemplates(new[] { "_74_Modelo", "_75_Modelo" }));
        Assert.Single(LibPlan.GroupTemplates(new[] { "A", "B", "C" }));
        Assert.Equal("Todos", LibPlan.GroupTemplates(new[] { "A", "B" })[0].Name);
        Assert.Empty(LibPlan.GroupTemplates(Array.Empty<string>())[0].Items);
    }

    [Fact]
    public void Checklist_explains_why_the_button_is_off()
    {
        var c = LibPlan.Checklist(true, null, 3, false, false, 0);
        Assert.Equal("✓ nome válido  ·  ✓ 3 destinos  ·  ✗ falta visualizar", LibPlan.ChecklistText(c));
        Assert.Equal("Aplicar ainda não: falta visualizar.", LibPlan.WhyDisabled(c, "Aplicar"));
        Assert.Equal("", LibPlan.WhyDisabled(LibPlan.Checklist(true, true, 1, true, false, 2), "Aplicar"));
        Assert.Contains("prévia desatualizada", LibPlan.ChecklistText(LibPlan.Checklist(true, true, 1, true, true, 2)));
        Assert.Contains("falta um nome válido", LibPlan.ChecklistText(LibPlan.Checklist(false, null, 0, false, false, 0)));
        Assert.Contains("nada a alterar", LibPlan.ChecklistText(LibPlan.Checklist(null, null, 1, true, false, 0)));
    }

    [Fact]
    public void Name_check_finds_existing_and_similar_libs()
    {
        var by = new Dictionary<string, HashSet<string>>
        {
            ["M1"] = new() { "libCartoes", "libBoletos" },
            ["M2"] = new() { "libCartoes" }
        };
        var i = LibPlan.CheckName("libCartoes", by);
        Assert.Equal(new[] { "M1", "M2" }, i.ExistsIn);
        Assert.Null(i.Similar);
        var s = LibPlan.CheckName("libCartoe", by);
        Assert.Empty(s.ExistsIn);
        Assert.Equal("libCartoes", s.Similar);
        Assert.Null(LibPlan.CheckName("libTintas", by).Similar);
        Assert.Contains("Já existe em 2 de 5", LibPlan.NameInfoText(i, 5));
        Assert.Contains("Parecido com", LibPlan.NameInfoText(s, 5));
        Assert.Equal("", LibPlan.NameInfoText(LibPlan.CheckName("novaLibX", by), 5));
    }

    [Fact]
    public void Diff_keeps_changed_lines_with_context()
    {
        var old = string.Join("\r\n", Enumerable.Range(1, 20).Select(i => "linha " + i));
        var neu = old.Replace("linha 10", "linha 10 mudou") + "\r\nfim";
        var d = LibPlan.Diff(old, neu);
        Assert.Equal((2, 1), (d.Added, d.Removed));
        Assert.Equal("+2 −1", d.CountText);
        Assert.Contains(d.Lines, l => l.Kind == LibDiffKind.Del && l.Text == "linha 10");
        Assert.Contains(d.Lines, l => l.Kind == LibDiffKind.Add && l.Text == "fim");
        Assert.Contains(d.Lines, l => l.Kind == LibDiffKind.Gap);
        Assert.DoesNotContain(d.Lines, l => l.Text == "linha 1");
        Assert.Equal("sem mudança", LibPlan.Diff("a", "a").CountText);
        var all = LibPlan.Diff("", "x\r\ny");
        Assert.Equal((2, 0), (all.Added, all.Removed));
        Assert.Equal((0, 2), (LibPlan.Diff("x\r\ny", "").Added, LibPlan.Diff("x\r\ny", "").Removed));
    }

    [Fact]
    public void Diff_for_a_plan_reads_the_old_file()
    {
        var dir = Path.Combine(Path.GetTempPath(), "msvn_lp_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var bat = Path.Combine(dir, "a.bat");
            File.WriteAllText(bat, "um\r\ndois");
            var p = new TemplatePlan { Template = "M1", BatPath = bat, NewBat = "um\r\ndois\r\ntres", NewJobConfig = "<x/>", OldJobConfig = "<y/>" };
            var d = LibPlan.DiffFor(p);
            Assert.Equal((2, 1), (d.Added, d.Removed));
            Assert.Contains(d.Lines, l => l.Text.Contains("Jenkins: job 'M1'"));
            Assert.Equal(0, LibPlan.DiffFor(new TemplatePlan { Template = "M", AlreadyExists = true, BatPath = bat, NewBat = "z" }).Added);
            var cmd = Path.Combine(dir, "lib.cmd");
            File.WriteAllText(cmd, "build");
            var rm = LibPlan.DiffFor(new TemplatePlan { Template = "M", IsRemoval = true, DeleteCmd = true, CmdPath = cmd });
            Assert.Equal((0, 1), (rm.Added, rm.Removed));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Texts_for_confirm_report_and_restore()
    {
        var t = LibPlan.ConfirmText("libX", false, 3, 1, true, true, @"C:\b");
        Assert.Contains("Gravar a lib libX em 3 pasta(s)/job(s) (modelos e versões de hoje).", t);
        Assert.Contains("Jenkins também será atualizado", t);
        Assert.Contains("1 destino(s) serão ignorados", t);
        Assert.Contains("Remover a lib libX", LibPlan.ConfirmText("libX", true, 1, 0, false, false, @"C:\b"));
        Assert.Contains("Jenkins não será alterado", LibPlan.ConfirmText("libX", true, 1, 0, false, false, @"C:\b"));
        Assert.True(LibPlan.NameConfirmed(" LIBx ", "libX"));
        Assert.False(LibPlan.NameConfirmed("lib", "libX"));
        var r = LibPlan.Report("libX", false, new[] { "M1", "M2" }, @"C:\b", new DateTime(2026, 12, 29, 10, 5, 0));
        Assert.Equal("29/12/2026 10:05 · Lib incluída: libX\r\nDestinos:\r\n  - M1\r\n  - M2\r\nCópia dos originais: C:\\b", r);
        Assert.Equal("10:05 · removida libX (1 destino)", LibPlan.HistoryLine("libX", true, 1, new DateTime(2026, 12, 29, 10, 5, 0)));
        Assert.Contains("não restaura sozinho", LibPlan.RestoreText(@"C:\b"));
    }
    [Fact]
    public void Multiple_names_are_parsed_checked_and_summarized()
    {
        Assert.Equal(new[] { "libA", "libB", "libC" }, LibPlan.ParseNames("libA\r\nlibB, liba ;libC  \n"));
        Assert.Empty(LibPlan.ParseNames("  \n "));
        var libs = new Dictionary<string, HashSet<string>> { ["M1"] = new() { "libA" }, ["M2"] = new() };
        var info = LibPlan.MultiNameInfoText(new[] { "libA", "libNova" }, libs, 2);
        Assert.Contains("libA (1 de 2)", info);
        Assert.Contains("1 de 2 libs incluídas", LibPlan.ApplySummary(new[] { ("libA", 3) }, new[] { ("libB", "erro x") }));
        Assert.Contains("libB: erro x", LibPlan.ApplySummary(new[] { ("libA", 3) }, new[] { ("libB", "erro x") }));
        Assert.Equal("2 libs incluídas: libA (3), libB (2).", LibPlan.ApplySummary(new[] { ("libA", 3), ("libB", 2) }, Array.Empty<(string, string)>()));
        Assert.StartsWith("Lib libA incluída em 3", LibPlan.ApplySummary(new[] { ("libA", 3) }, Array.Empty<(string, string)>()));
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("iso-8859-1")]   // arquivo ANSI
    public void Diff_preview_shows_accents_and_does_not_mark_untouched_lines(string encoding)
    {
        var bat = Path.Combine(Path.GetTempPath(), "msvn_lp_" + Guid.NewGuid().ToString("N") + ".bat");
        File.WriteAllBytes(bat, System.Text.Encoding.GetEncoding(encoding).GetBytes(":: extensão\r\necho geração\r\n"));
        // o plano le e grava em Latin1 (byte a byte), como o TemplateLibService
        var novo = File.ReadAllText(bat, System.Text.Encoding.Latin1) + "echo novo\r\n";

        var d = LibPlan.DiffFor(new TemplatePlan { Template = "M", BatPath = bat, NewBat = novo });

        Assert.Equal(1, d.Added);
        Assert.Equal(0, d.Removed);
        Assert.Contains(d.Lines, l => l.Text == ":: extensão");
        Assert.Contains(d.Lines, l => l.Text == "echo geração");
        File.Delete(bat);
    }
}
