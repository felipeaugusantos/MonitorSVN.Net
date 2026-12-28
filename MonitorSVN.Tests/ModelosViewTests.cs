using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class ModelosViewTests
{
    [Fact]
    public void Compare_splits_by_presence_ignoring_case()
    {
        var d = ModelosView.Compare(["A", "b", "c"], ["B", "c", "d"]);
        Assert.Equal(["A"], d.OnlyMine);
        Assert.Equal(["d"], d.OnlyOther);
        Assert.Equal(2, d.Both);
        Assert.Equal("1 só neste · 1 só em M2 · 2 em comum", ModelosView.DiffText(d, "M2"));
    }

    [Fact]
    public void Search_needs_every_word_and_sort_goes_both_ways()
    {
        Assert.True(ModelosView.Matches("Dll.Cartoes.Core", "cartoes core"));
        Assert.False(ModelosView.Matches("Dll.Cartoes.Core", "cartoes boleto"));
        Assert.True(ModelosView.Matches("x", ""));
        Assert.Equal(["a", "B", "c"], ModelosView.Sort(["c", "a", "B"], true));
        Assert.Equal(["c", "B", "a"], ModelosView.Sort(["c", "a", "B"], false));
    }

    [Fact]
    public void Error_cause_and_name_detection()
    {
        Assert.Contains("não existe", ModelosView.ErrorCause(new DirectoryNotFoundException()));
        Assert.Contains("_FechamentoArquivos.bat", ModelosView.ErrorCause(new FileNotFoundException()));
        Assert.Contains("permissão", ModelosView.ErrorCause(new UnauthorizedAccessException()));
        Assert.Contains("respondeu", ModelosView.ErrorCause(new IOException()));
        Assert.True(ModelosView.LooksLikeLibName(" Dll.Cartoes_1 "));
        Assert.False(ModelosView.LooksLikeLibName("duas palavras"));
        Assert.False(ModelosView.LooksLikeLibName("a\nb"));
        Assert.False(ModelosView.LooksLikeLibName(""));
    }

    [Fact]
    public void Where_text_lists_models()
    {
        var m = new Dictionary<string, IReadOnlyList<string>?> { ["M1"] = new List<string> { "x" }, ["M2"] = new List<string> { "y" }, ["M3"] = null };
        var t = ModelosView.WhereText("x", m);
        Assert.Contains("Existe em: M1.", t);
        Assert.Contains("Não existe em: M2.", t);
        Assert.Contains("Não foi possível ler: M3.", t);
        Assert.Contains("nenhum modelo", ModelosView.WhereText("zz", new Dictionary<string, IReadOnlyList<string>?> { ["M1"] = new List<string>() }));
    }

    [Fact]
    public void Misc_texts()
    {
        Assert.Equal("lido às 14:32 · arquivo alterado em 12/01 09:10", ModelosView.ReadStamp(new DateTime(2026, 1, 15, 14, 32, 0), new DateTime(2026, 1, 12, 9, 10, 0)));
        Assert.Equal("lido às 14:32", ModelosView.ReadStamp(new DateTime(2026, 1, 15, 14, 32, 0), null));
        Assert.Equal(["c", "b", "a"], ModelosView.PushRecent(["b", "a"], "c"));
        Assert.Equal(["B", "a"], ModelosView.PushRecent(["b", "a"], "B"));
        Assert.Equal(2, ModelosView.PushRecent(["x", "y", "z"], "n", 2).Count);
        Assert.Equal("", ModelosView.SelectionText(0, 9));
        Assert.Equal("3 selecionadas de 9", ModelosView.SelectionText(3, 9));
        Assert.Equal(("n", null), ModelosView.Changed(["a"], ["a", "n"]));
        Assert.Equal((null, "a"), ModelosView.Changed(["a", "b"], ["b"]));
        Assert.Equal("M · …", ModelosView.CountLabel("M", null, true));
        Assert.Equal("M · 1.200", ModelosView.CountLabel("M", 1200, false).Replace(',', '.'));
        Assert.Equal("M", ModelosView.CountLabel("M", null, false));
    }
}
