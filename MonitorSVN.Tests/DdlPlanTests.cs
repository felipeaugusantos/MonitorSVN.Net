using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class DdlPlanTests
{
    private static readonly DateTime Now = new(2026, 12, 29, 15, 0, 0);

    [Fact]
    public void Age_levels_and_text()
    {
        Assert.Equal("hoje", DdlPlan.AgeText(Now.AddHours(-3), Now));
        Assert.Equal("ontem", DdlPlan.AgeText(Now.AddDays(-1), Now));
        Assert.Equal("há 9 dias", DdlPlan.AgeText(Now.AddDays(-9), Now));
        Assert.Equal(0, DdlPlan.Level(Now.AddDays(-3), Now));
        Assert.Equal(1, DdlPlan.Level(Now.AddDays(-4), Now));
        Assert.Equal(1, DdlPlan.Level(Now.AddDays(-7), Now));
        Assert.Equal(2, DdlPlan.Level(Now.AddDays(-8), Now));
        Assert.Equal(0, DdlPlan.Level(Now.AddDays(2), Now));
        Assert.Equal("Atrasado", DdlPlan.LevelText(2));
    }

    [Fact]
    public void Headline_summarises_the_state()
    {
        Assert.Equal("12 não aplicados em 3 bancos · o mais antigo tem 9 dias · 40 aplicados · 2 ignorados · atualizado há 4 min",
            DdlPlan.Headline(12, 40, 2, 3, 9, TimeSpan.FromMinutes(4)));
        Assert.Equal("Nada pendente · 1 aplicado", DdlPlan.Headline(0, 1, 0, 0, null, null));
        Assert.Contains("1 não aplicado em 1 banco · o mais antigo é de hoje", DdlPlan.Headline(1, 0, 0, 1, 0, TimeSpan.Zero));
        Assert.EndsWith("atualizado agora", DdlPlan.Headline(1, 0, 0, 1, 0, TimeSpan.Zero));
    }

    [Fact]
    public void Req_list_is_sorted_and_distinct()
    {
        Assert.Equal("1234, 1240, 1255", DdlPlan.ReqList(new[] { 1255, 1234, 1240, 1234 }));
        Assert.Equal("", DdlPlan.ReqList(Array.Empty<int>()));
    }

    [Fact]
    public void Search_parses_operators_and_matches_all_terms()
    {
        var s = DdlPlan.ParseSearch("pedido banco:AUTCOM autor:\"felipe s\" versão:48.2 objeto:NOTA req:12");
        Assert.Equal(new[] { "pedido" }, s.Free);
        Assert.Equal(new[] { "AUTCOM" }, s.Databases);
        Assert.Equal(new[] { "felipe s" }, s.Authors);
        Assert.Equal(new[] { "48.2" }, s.Versions);
        Assert.Equal(new[] { "NOTA" }, s.Objects);
        Assert.Equal(new[] { "12" }, s.Reqs);
        Assert.True(DdlPlan.ParseSearch(" ").IsEmpty);
        Assert.True(DdlPlan.Matches(s, 1234, "48.2.30", "BANCO_AUTCOM_1", "felipe santos", "PEDIDO, NOTA_ITEM"));
        Assert.False(DdlPlan.Matches(s, 1234, "48.2.30", "BANCO_OUTRO", "felipe santos", "PEDIDO, NOTA_ITEM"));
        Assert.False(DdlPlan.Matches(s, 99, "48.2.30", "BANCO_AUTCOM_1", "felipe santos", "PEDIDO, NOTA_ITEM"));
        Assert.True(DdlPlan.Matches(DdlPlan.ParseSearch(""), 1, "", "", "", ""));
    }

    [Fact]
    public void Short_summary_and_folder_state()
    {
        var text = DdlPlan.ShortSummary(1234, "2 pendente(s)", new[] { ("379.48.2.30", (string?)"BANCO_X", 2, 1, 0), ("379.48.2.31", (string?)null, 0, 0, 0) });
        Assert.Equal("Req 1234: 2 pendente(s)\r\n- 379.48.2.30 (BANCO_X): 2 pendentes, 1 aplicado\r\n- 379.48.2.31: nada a conferir", text);
        Assert.Equal("Não aplicado", DdlPlan.FolderState(1, 1, 0));
        Assert.Equal("Conferir à mão", DdlPlan.FolderState(0, 1, 2));
        Assert.Equal("Aplicado", DdlPlan.FolderState(0, 1, 0));
        Assert.Equal("Sem DDL", DdlPlan.FolderState(0, 0, 0));
    }

    [Fact]
    public void Group_and_empty_texts()
    {
        Assert.Equal("ReqText", DdlPlan.GroupProperty(1));
        Assert.Null(DdlPlan.GroupProperty(0));
        Assert.Equal("1234 — 2 linhas", DdlPlan.GroupHeader("1234", 2));
        Assert.Equal("(nenhum) — 1 linha", DdlPlan.GroupHeader("", 1));
        Assert.Contains("F5", DdlPlan.PendingEmpty(false));
        Assert.Contains("Apague a busca", DdlPlan.PendingEmpty(true));
    }
}
