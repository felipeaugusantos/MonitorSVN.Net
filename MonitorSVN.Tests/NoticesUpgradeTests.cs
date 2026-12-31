using System.Windows;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class NoticesUpgradeTests
{
    private static NoticeItem N(NoticeKind k, NoticeSeverity s, string title, string text = "", bool read = false, DateTime? at = null) =>
        new() { Kind = k, Severity = s, Title = title, Text = text, Read = read, Time = at ?? DateTime.Now };

    [Fact]
    public void Chips_filter_by_kind_severity_and_read()
    {
        var err = N(NoticeKind.Build, NoticeSeverity.Error, "x");
        var ddl = N(NoticeKind.Ddl, NoticeSeverity.Warning, "y", read: true);
        var mon = N(NoticeKind.Monitor, NoticeSeverity.Info, "z");
        Assert.True(NoticeFilter.Matches(err, NoticeChip.Errors) && NoticeFilter.Matches(err, NoticeChip.Build));
        Assert.True(NoticeFilter.Matches(ddl, NoticeChip.Ddl) && !NoticeFilter.Matches(ddl, NoticeChip.Unread));
        Assert.True(NoticeFilter.Matches(mon, NoticeChip.Other) && NoticeFilter.Matches(mon, NoticeChip.All));
    }

    [Fact]
    public void Search_needs_every_term_in_title_or_text()
    {
        var n = N(NoticeKind.Ddl, NoticeSeverity.Warning, "DDL pendente", "REQ 474378 saiu na versão 48.2");
        Assert.True(NoticeFilter.MatchesSearch(n, ""));
        Assert.True(NoticeFilter.MatchesSearch(n, "474378 ddl"));
        Assert.False(NoticeFilter.MatchesSearch(n, "474378 xyz"));
    }

    [Fact]
    public void Day_label_today_yesterday_or_date()
    {
        var today = new DateTime(2026, 12, 28, 10, 0, 0);
        Assert.Equal("Hoje", NoticeFilter.DayLabel(today.AddHours(-3), today));
        Assert.Equal("Ontem", NoticeFilter.DayLabel(today.AddDays(-1), today));
        Assert.Equal("20/12/2026", NoticeFilter.DayLabel(today.AddDays(-8), today));
    }

    [Fact]
    public void Take_and_restore_bring_notices_back()
    {
        var c = new NoticeCenter();
        var now = DateTime.Now;
        c.Add(NoticeKind.Build, NoticeSeverity.Error, "a", "1", now);
        c.Add(NoticeKind.Build, NoticeSeverity.Info, "b", "2", now);
        var a = c.Items.First(i => i.Title == "a");
        var taken = c.Take(a.Id);
        Assert.NotNull(taken);
        Assert.Single(c.Items);
        c.Restore([taken!]);
        Assert.Equal(2, c.Items.Count);
        c.MarkAllRead();
        var read = c.TakeRead();
        Assert.Equal(2, read.Count);
        Assert.Empty(c.Items);
        c.Restore(read);
        Assert.Equal(2, c.Items.Count);
        Assert.Equal(2, c.ReadCount);
    }

    [Fact]
    public void Window_builds_and_lays_out_with_grouping()
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var c = new NoticeCenter();
                c.Add(NoticeKind.Ddl, NoticeSeverity.Warning, "DDL", "REQ 474378 saiu", DateTime.Now);
                c.Add(NoticeKind.Build, NoticeSeverity.Error, "Erro", "x", DateTime.Now.AddDays(-1));
                var w = new NoticesWindow(null!, c, _ => { });
                w.Measure(new Size(1000, 740));
                w.Arrange(new Rect(0, 0, 1000, 740));
                w.UpdateLayout();
                Assert.Equal("Central de avisos", w.Title);
                // mostra de verdade: o Refresh (cartoes, agrupamento por dia, selecao) roda no Loaded
                w.ShowActivated = false;
                w.Show();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                w.Close();
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    [Fact]
    public void Window_survives_new_notices_grouping_collapse_and_both_layouts()
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var c = new NoticeCenter();
                for (var k = 0; k < 30; k++)
                    c.Add((NoticeKind)(k % 4), (NoticeSeverity)(k % 3), "T" + k, "REQ 47437" + (k % 10) + " linha\nmais", DateTime.Now.AddHours(-k * 5));
                var w = new NoticesWindow(null!, c, _ => { }) { Width = 1300, Height = 760 };
                w.ShowActivated = false;
                w.Show();
                var d = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                d.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var grid = (System.Windows.Controls.DataGrid)typeof(NoticesWindow).GetField("_grid", flags)!.GetValue(w)!;
                Assert.Equal("", NoticeView.LastText(Array.Empty<NoticeItem>()));
                Assert.Null(((System.Windows.Controls.Button)typeof(NoticesWindow).GetField("_clear", flags)!.GetValue(w)!).Parent);   // "Limpar lidos" fica no menu
                Assert.Equal("Limpar ▾", ((System.Windows.Controls.Button)typeof(NoticesWindow).GetField("_older", flags)!.GetValue(w)!).Content);
                Assert.Equal(System.Windows.Controls.DataGridGridLinesVisibility.None, grid.GridLinesVisibility);   // sem linhas entre os avisos
                Assert.Equal(System.Windows.Controls.ScrollBarVisibility.Disabled, System.Windows.Controls.ScrollViewer.GetHorizontalScrollBarVisibility(grid));   // sem rolagem horizontal
                var body = (System.Windows.Controls.Grid)typeof(NoticesWindow).GetField("_body", flags)!.GetValue(w)!;
                Assert.Equal(2, body.ColumnDefinitions.Count);   // 1300 px: lista e detalhe lado a lado
                var detail = (System.Windows.Controls.TextBox)typeof(NoticesWindow).GetField("_detail", flags)!.GetValue(w)!;
                Assert.False(string.IsNullOrWhiteSpace(detail.Text) && grid.SelectedItem is null);   // sem selecao: dica no lugar de caixa vazia
                c.Add(NoticeKind.Build, NoticeSeverity.Error, "Novo", "texto", DateTime.Now);   // chega com a janela aberta
                d.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                c.MarkAllRead();
                d.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                w.Width = 800;   // layout estreito
                w.UpdateLayout();
                d.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Equal("Central de avisos", w.Title);   // tudo lido: sem contagem
                Assert.Equal(2, body.RowDefinitions.Count);   // 800 px: empilhado
                w.Close();
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }
}
