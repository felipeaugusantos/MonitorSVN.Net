using System.Windows;
using MonitorSVN.Models;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class ConsultaSvnUpgradeTests
{
    private const string Xml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <log>
          <logentry revision="507110"><author>ana</author><date>2026-12-10T15:30:00.000000Z</date>
            <paths>
              <path action="M" kind="file">/Fontes/379.48.2.30.74.152/src/untB.pas</path>
              <path action="A" kind="file">/Fontes/379.48.2.30.74.150/src/untA.pas</path>
            </paths>
            <msg>Corrige o calculo</msg></logentry>
        </log>
        """;

    [Fact]
    public void Rows_carry_changed_files_with_action_sorted_by_path()
    {
        var row = SvnQuery.ParseRows(Xml, "/Fontes/").Single();
        Assert.Equal(2, row.Paths!.Count);
        Assert.StartsWith("A /Fontes/379.48.2.30.74.150", row.Paths[0]);
        Assert.StartsWith("M /Fontes/379.48.2.30.74.152", row.Paths[1]);
        Assert.Contains(Environment.NewLine, row.FilesText);
    }

    [Fact]
    public void Merge_unions_the_paths_of_the_same_revision()
    {
        var a = new SvnCommitRow(5, DateTime.Now, "ana", "v1", "m", ["M /a/x"]);
        var b = new SvnCommitRow(5, DateTime.Now, "ana", "v2", "m", ["M /a/x", "A /b/y"]);
        var merged = SvnQuery.Merge([[a], [b]], 10).Single();
        Assert.Equal(["M /a/x", "A /b/y"], merged.Paths);
        Assert.Equal(["v1", "v2"], merged.VersionList);
    }

    [Fact]
    public void Version_counts_order_by_frequency_then_name()
    {
        var rows = new[]
        {
            new SvnCommitRow(1, DateTime.Now, "a", "v2, v1", ""), new SvnCommitRow(2, DateTime.Now, "a", "v1", ""),
            new SvnCommitRow(3, DateTime.Now, "a", "", ""),
        };
        Assert.Equal([("v1", 2), ("v2", 1)], SvnQuery.VersionCounts(rows));
    }

    [Fact]
    public void When_text_today_yesterday_or_date()
    {
        var today = new DateTime(2026, 12, 28, 10, 0, 0);
        Assert.Equal("hoje 09:05", SvnCommitRow.When(new DateTime(2026, 12, 28, 9, 5, 0), today));
        Assert.Equal("ontem 14:32", SvnCommitRow.When(new DateTime(2026, 12, 27, 14, 32, 0), today));
        Assert.Equal("23/12 14:32", SvnCommitRow.When(new DateTime(2026, 12, 23, 14, 32, 0), today));
    }

    [Fact]
    public void Window_builds_and_shows_in_the_initial_state()
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var w = new ConsultaSvnWindow(null!, new AppSettings());
                w.Measure(new Size(1100, 700));
                w.Arrange(new Rect(0, 0, 1100, 700));
                w.UpdateLayout();
                Assert.Equal("Consulta SVN", w.Title);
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
    public void Window_builds_with_a_data_folder_and_every_grouping_and_detail_state()
    {
        Exception? error = null;
        var dir = Path.Combine(Path.GetTempPath(), "consulta-win-" + Guid.NewGuid().ToString("N"));
        var t = new Thread(() =>
        {
            try
            {
                var prefs = new MonitorSVN.Services.ConsultaPrefs { Me = "ana" };
                MonitorSVN.Services.ConsultaView.AddFavorite(prefs, "autor:ana versão:379.48");
                MonitorSVN.Services.ConsultaView.SavePrefs(dir, prefs);
                var w = new ConsultaSvnWindow(null!, new AppSettings { Directories = { "/a/", "/b/" } }, () => Array.Empty<LogEntry>(), _ => null, dir);
                w.ShowActivated = false;
                w.Show();
                for (var i = 0; i < 3; i++)
                {
                    w.Measure(new Size(1100, 700));
                    w.Arrange(new Rect(0, 0, 1100, 700));
                    w.UpdateLayout();
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }
                // Ctrl+D esconde e mostra o detalhe sem erro
                for (var i = 0; i < 2; i++)
                {
                    w.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                        new System.Windows.Interop.HwndSource(0, 0, 0, 0, 0, "t", IntPtr.Zero), 0, System.Windows.Input.Key.D)
                    { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent });
                    w.UpdateLayout();
                }
                w.Close();
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (IOException) { }
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    [Fact]
    public void A_loaded_result_builds_groups_chips_highlights_detail_and_neighbors()
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var w = new ConsultaSvnWindow(null!, new AppSettings { Directories = { "/a/" } }, () => Array.Empty<LogEntry>(), _ => null);
                w.ShowActivated = false;
                w.Show();
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                T Field<T>(string name) => (T)typeof(ConsultaSvnWindow).GetField(name, flags)!.GetValue(w)!;
                var rows = new List<SvnCommitRow>
                {
                    new(30, DateTime.Now, "ana", "379.48.2.30.74.150.100.C", "erro na geração\nlinha 2", new[] { "M /Padrao/x/a.dpk", "A /Padrao/y/b.pas" }),
                    new(20, DateTime.Now.AddDays(-1), "bia", "379.48.2.30.74.150.45.C", "ddl", new[] { "M /Padrao/x/a.dpk" }),
                    new(10, DateTime.Now.AddDays(-2), "ana", "379.48.2.30.74.150.100.C", "primeiro", new[] { "D /Padrao/x/c.pas" }),
                };
                rows = SvnView.WithMonitor(rows, Array.Empty<LogEntry>());
                typeof(ConsultaSvnWindow).GetField("_rows", flags)!.SetValue(w, rows);
                typeof(ConsultaSvnWindow).GetMethod("ShowResult", flags)!.Invoke(w, new object[] { "", new SvnQueryResult(rows, new()) });
                var grid = Field<System.Windows.Controls.DataGrid>("_grid");
                // sem linhas entre os commits; monitor e Jenkins ficam no menu "Mais"
                Assert.Equal(System.Windows.Controls.DataGridGridLinesVisibility.None, grid.GridLinesVisibility);
                Assert.Null(Field<System.Windows.Controls.Button>("_jenkins").Parent);
                Assert.NotNull(Field<System.Windows.Controls.Button>("_detailMore").Parent);
                var group = Field<System.Windows.Controls.ComboBox>("_group");
                foreach (var index in new[] { 1, 2, 0 }) { group.SelectedIndex = index; w.UpdateLayout(); }
                Assert.Equal(3, grid.Items.Count);
                Assert.True(Field<System.Windows.Controls.Primitives.ButtonBase>("_copy").IsEnabled);
                grid.SelectedIndex = 0;   // r30: o anterior da mesma versao e a r10
                w.UpdateLayout();
                Assert.True(Field<System.Windows.Controls.Button>("_prev").IsEnabled);
                Assert.False(Field<System.Windows.Controls.Button>("_next").IsEnabled);
                Field<System.Windows.Controls.Button>("_prev").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(10L, ((SvnCommitRow)grid.SelectedItem).Revision);
                var folders = Field<System.Windows.Controls.CheckBox>("_byFolder");
                folders.IsChecked = true;
                folders.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                grid.SelectedItems.Add(rows[0]);   // dois commits: o diff entre eles fica disponivel
                w.UpdateLayout();
                Assert.True(Field<System.Windows.Controls.Button>("_range").IsEnabled);
                Assert.Contains("3 commits", Field<System.Windows.Controls.TextBlock>("_headline").Text);
                Assert.Equal(System.Windows.Visibility.Visible, Field<System.Windows.Controls.Button>("_range").Visibility);
                // depois da consulta os filtros extras ficam recolhidos ate o usuario pedir
                typeof(ConsultaSvnWindow).GetField("_hasSearched", flags)!.SetValue(w, true);
                typeof(ConsultaSvnWindow).GetMethod("ApplyMore", flags)!.Invoke(w, null);
                var more = Field<System.Windows.Controls.Button>("_more");
                var moreBox = Field<System.Windows.Controls.StackPanel>("_moreResults");
                Assert.Equal(System.Windows.Visibility.Collapsed, moreBox.Visibility);
                Assert.Equal(System.Windows.Visibility.Collapsed, Field<System.Windows.Controls.StackPanel>("_shortcutsBox").Visibility);
                more.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(System.Windows.Visibility.Visible, moreBox.Visibility);
                Assert.Equal(System.Windows.Visibility.Visible, Field<System.Windows.Controls.StackPanel>("_shortcutsBox").Visibility);
                more.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                grid.SelectedItems.Clear();
                grid.SelectedIndex = 0;
                w.UpdateLayout();
                Assert.Equal(System.Windows.Visibility.Collapsed, Field<System.Windows.Controls.Button>("_range").Visibility);
                var query = Field<System.Windows.Controls.TextBox>("_query");
                var hint = Field<System.Windows.Controls.TextBlock>("_queryHint");
                Assert.Equal(System.Windows.Visibility.Visible, hint.Visibility);
                query.Text = "ddl";
                Assert.Equal(System.Windows.Visibility.Collapsed, hint.Visibility);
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
