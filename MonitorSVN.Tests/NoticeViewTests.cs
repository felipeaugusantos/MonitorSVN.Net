using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class NoticeViewTests
{
    private static readonly DateTime Now = new(2026, 1, 15, 15, 0, 0);

    private static NoticeItem N(string title, NoticeSeverity sev, NoticeKind kind, DateTime t, bool read = false, string text = "linha 1\nlinha 2") =>
        new() { Title = title, Severity = sev, Kind = kind, Time = t, Read = read, Text = text };

    private static List<NoticeItem> Data() =>
    [
        N("a", NoticeSeverity.Error, NoticeKind.Build, Now.AddMinutes(-5)),
        N("b", NoticeSeverity.Warning, NoticeKind.Ddl, Now.AddHours(-3), true, "REQ 474378 saiu nas versoes"),
        N("c", NoticeSeverity.Info, NoticeKind.Monitor, Now.AddDays(-1)),
        N("d", NoticeSeverity.Error, NoticeKind.Build, Now.AddDays(-9)),
    ];

    [Fact]
    public void Filters_combine_and_report_active()
    {
        var d = Data();
        Assert.Equal(4, d.Count(i => NoticeView.Matches(i, new NoticeQuery(), Now)));
        Assert.Equal(2, d.Count(i => NoticeView.Matches(i, new NoticeQuery(Severity: NoticeSeverity.Error), Now)));
        Assert.Equal(2, d.Count(i => NoticeView.Matches(i, new NoticeQuery(Period: NoticePeriod.Today), Now)));
        Assert.Equal(3, d.Count(i => NoticeView.Matches(i, new NoticeQuery(Period: NoticePeriod.Week), Now)));
        Assert.Single(d.Where(i => NoticeView.Matches(i, new NoticeQuery(NoticeChip.Errors, NoticeSeverity.Error, NoticePeriod.Today), Now)));
        Assert.Single(d.Where(i => NoticeView.Matches(i, new NoticeQuery(Search: "474378"), Now)));
        Assert.False(NoticeView.IsActive(new NoticeQuery()));
        Assert.True(NoticeView.IsActive(new NoticeQuery(Search: "x")));
        Assert.Equal("2 de 4 aviso(s)", NoticeView.CountText(2, 4));
        Assert.Equal("4 aviso(s)", NoticeView.CountText(4, 4));
    }

    [Fact]
    public void Summary_title_and_next_unread()
    {
        var d = Data();
        var s = NoticeView.Summary(d);
        Assert.StartsWith("3 não lidos · 2 erros", s);
        Assert.Equal("Tudo lido", NoticeView.Summary([N("x", NoticeSeverity.Info, NoticeKind.Build, DateTime.Today.AddHours(1), true)]).Split(" · ")[0]);
        Assert.Equal("Nenhum aviso guardado.", NoticeView.Summary([]));
        Assert.Equal("Central de avisos (3)", NoticeView.WindowTitle(3));
        Assert.Equal("Central de avisos", NoticeView.WindowTitle(0));

        Assert.Equal("c", NoticeView.NextUnread(d, d[0].Id)!.Title);   // b esta lido
        Assert.Equal("a", NoticeView.NextUnread(d, d[3].Id)!.Title);   // da a volta
        Assert.Equal("a", NoticeView.NextUnread(d, null)!.Title);
        Assert.Null(NoticeView.NextUnread([N("x", NoticeSeverity.Info, NoticeKind.Build, Now, true)], null));
        Assert.Null(NoticeView.NextUnread([], null));
    }

    [Fact]
    public void Preview_relative_and_symbols()
    {
        Assert.Equal("linha 1", NoticeView.Preview("linha 1\nlinha 2"));
        Assert.Equal("abcd…", NoticeView.Preview("abcdefghij", 5));
        Assert.Equal("", NoticeView.Preview(null));
        Assert.Equal("agora", NoticeView.Relative(Now.AddSeconds(-10), Now));
        Assert.Equal("há 12 min", NoticeView.Relative(Now.AddMinutes(-12), Now));
        Assert.Equal("há 3 h", NoticeView.Relative(Now.AddHours(-3), Now));
        Assert.Equal("08:00", NoticeView.Relative(Now.AddHours(-7), Now));
        Assert.Equal("14/01 15:00", NoticeView.Relative(Now.AddDays(-1), Now));
        Assert.Equal("✕", NoticeView.SeveritySymbol(NoticeSeverity.Error));
        Assert.Equal("⚠", NoticeView.SeveritySymbol(NoticeSeverity.Warning));
        Assert.Equal("ℹ", NoticeView.SeveritySymbol(NoticeSeverity.Info));
    }

    [Fact]
    public void Item_display_properties_do_not_reach_the_json_file()
    {
        var item = N("t", NoticeSeverity.Error, NoticeKind.Ddl, Now, text: "REQ 474378 saiu\nmais");
        Assert.Equal("✕ Erro", item.SeverityLabel);
        Assert.StartsWith("REQ 474378 · REQ 474378 saiu", item.PreviewText);
        var json = System.Text.Json.JsonSerializer.Serialize(item);
        Assert.DoesNotContain("PreviewText", json);
        Assert.DoesNotContain("SeverityLabel", json);
        Assert.DoesNotContain("RelativeText", json);
        Assert.DoesNotContain("GroupText", json);
    }

    [Fact]
    public void Groups_and_texts()
    {
        var d = Data();
        Assert.Equal("Hoje", NoticeView.GroupKey(d[0], NoticeGroup.Day, Now));
        Assert.Equal("Ontem", NoticeView.GroupKey(d[2], NoticeGroup.Day, Now));
        Assert.Equal("Build", NoticeView.GroupKey(d[0], NoticeGroup.Kind, Now));
        Assert.Equal("Erro", NoticeView.GroupKey(d[0], NoticeGroup.Severity, Now));
        Assert.Equal("Hoje (3) · 2 não lido(s)", NoticeView.GroupLabel("Hoje", 3, 2));
        Assert.Equal("Hoje (3)", NoticeView.GroupLabel("Hoje", 3, 0));
        Assert.Equal("Hoje", NoticeView.KeyOfLabel("Hoje (3) · 2 não lido(s)"));
        Assert.Contains("120 de 300", NoticeView.RetentionText(120));
        Assert.Equal("Desfazer (7 s)", NoticeView.UndoLabel(7));
        Assert.Equal("", NoticeView.SelectionText(1));
        Assert.Equal("3 avisos selecionados", NoticeView.SelectionText(3));
        Assert.Equal("2 avisos novos chegaram.", NoticeView.NewText(2));
        Assert.Contains("Limpar filtros", NoticeView.EmptyText(true, true));
        Assert.Contains("Nenhum aviso ainda", NoticeView.EmptyText(false, false));
    }

    [Fact]
    public void Center_batch_operations_can_be_undone()
    {
        var c = new NoticeCenter();
        c.Add(NoticeKind.Build, NoticeSeverity.Error, "a", "x", Now);
        c.Add(NoticeKind.Build, NoticeSeverity.Error, "b", "y", Now.AddMinutes(1));
        c.Add(NoticeKind.Build, NoticeSeverity.Error, "c", "z", Now.AddDays(-3));
        var ids = c.Items.Select(i => i.Id).ToList();
        c.MarkMany(ids.Take(2), true);
        Assert.Equal(2, c.ReadCount);
        var removed = c.TakeMany(ids.Take(2));
        Assert.Equal(2, removed.Count);
        Assert.Single(c.Items);
        c.Restore(removed);
        Assert.Equal(3, c.Items.Count);
        var old = c.TakeOlderThan(Now.AddDays(-1));
        Assert.Single(old);
        Assert.Equal(2, c.Items.Count);
    }
}
