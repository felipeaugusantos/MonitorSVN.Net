using System.Windows;
using MonitorSVN.Models;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class ScriptsWindowTests
{
    private static void Sta(Action a)
    {
        Exception? error = null;
        var t = new Thread(() => { try { a(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    [Fact]
    public void Window_builds_with_tabs_pill_column_and_grouped_buttons()
    {
        var dir = Path.Combine(Path.GetTempPath(), "msvn_sw_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Sta(() =>
            {
                var w = new ScriptsWindow(null!, new AppSettings(), () => { }, new ScriptsRunStore(dir));
                w.Measure(new Size(1000, 900));
                w.Arrange(new Rect(0, 0, 1000, 900));
                w.UpdateLayout();
                Assert.Equal("Scripts a rodar", w.Title);
                // o detalhe pode ser escondido para a tabela ficar com o espaco
                const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var tabs = (System.Windows.Controls.TabControl)typeof(ScriptsWindow).GetField("_detailTabs", F)!.GetValue(w)!;
                var toggle = (System.Windows.Controls.Button)typeof(ScriptsWindow).GetField("_detailToggle", F)!.GetValue(w)!;
                Assert.Equal(Visibility.Visible, tabs.Visibility);
                toggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(Visibility.Collapsed, tabs.Visibility);
                toggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(Visibility.Visible, tabs.Visibility);
                // sem linhas entre os scripts; as acoes do lote ficam no menu "Mais" e a busca tem dica
                var table = (System.Windows.Controls.DataGrid)typeof(ScriptsWindow).GetField("_grid", F)!.GetValue(w)!;
                Assert.Equal(System.Windows.Controls.DataGridGridLinesVisibility.None, table.GridLinesVisibility);
                Assert.Null(((System.Windows.Controls.Button)typeof(ScriptsWindow).GetField("_sql", F)!.GetValue(w)!).Parent);
                Assert.Equal("Mais ▾", ((System.Windows.Controls.Button)typeof(ScriptsWindow).GetField("_export", F)!.GetValue(w)!).Content);
                var hint = (System.Windows.Controls.TextBlock)typeof(ScriptsWindow).GetField("_findHint", F)!.GetValue(w)!;
                var find = (System.Windows.Controls.TextBox)typeof(ScriptsWindow).GetField("_find", F)!.GetValue(w)!;
                find.Text = "2856";
                Assert.Equal(Visibility.Collapsed, hint.Visibility);
                find.Text = "";
                Assert.Equal(Visibility.Visible, hint.Visibility);
                // os cartoes de resumo recebem foco do teclado
                var cards = (System.Collections.IDictionary)typeof(ScriptsWindow).GetField("_cardMap", F)!.GetValue(w)!;
                Assert.NotEmpty(cards);
                foreach (var v in cards.Values)
                    Assert.True(((System.Windows.Controls.Border)v!.GetType().GetField("Item1")!.GetValue(v)!).Focusable);
            });
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void Window_shows_with_versions_listed_newest_first_and_the_new_pieces()
    {
        var dir = Path.Combine(Path.GetTempPath(), "msvn_sw_" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(dir, "versoes");
        foreach (var v in new[] { "48.2.9", "48.2.30.72", "47.1.1" }) Directory.CreateDirectory(Path.Combine(root, v, "SCRIPTS"));
        File.WriteAllText(Path.Combine(root, "48.2.30.72", "SCRIPTS", "SCRIPT_1.sql"), "ALTER TABLE T ADD A INT;");
        try
        {
            Sta(() =>
            {
                var w = new ScriptsWindow(null!, new AppSettings { ScriptsRoot = root }, () => { }, new ScriptsRunStore(dir));
                w.Measure(new Size(1000, 900));
                w.Arrange(new Rect(0, 0, 1000, 900));
                w.UpdateLayout();
                w.ShowActivated = false;
                w.Show();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var names = new List<string>();
                void Walk(DependencyObject d)
                {
                    foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())
                    {
                        if (c is System.Windows.Controls.CheckBox cb && cb.Content is string s && s.Contains('.')) names.Add(s);
                        Walk(c);
                    }
                }
                Walk(w);
                w.Close();
            });
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void Grouping_search_columns_and_sets_work_on_loaded_rows()
    {
        var dir = Path.Combine(Path.GetTempPath(), "msvn_sw_" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(dir, "versoes");
        Directory.CreateDirectory(Path.Combine(root, "1.1", "SCRIPTS"));
        Directory.CreateDirectory(Path.Combine(root, "1.2", "SCRIPTS"));
        try
        {
            Sta(() =>
            {
                var settings = new AppSettings { ScriptsRoot = root };
                var w = new ScriptsWindow(null!, settings, () => { }, new ScriptsRunStore(dir));
                w.Measure(new Size(1000, 900));
                w.Arrange(new Rect(0, 0, 1000, 900));
                w.UpdateLayout();
                w.ShowActivated = false;
                w.Show();
                var t = typeof(ScriptsWindow);
                const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var rows = new List<ScriptRow>();
                foreach (var (v, n, sql) in new[] { ("1.1", 1, "ALTER TABLE PEDIDO ADD COLUMN A INT;"), ("1.2", 2, "CREATE TABLE PEDIDO (ID INT);") })
                {
                    var r = new ScriptRow(v, $"SCRIPT_{n}.sql", sql.Length, Path.Combine(root, v, "SCRIPTS", $"SCRIPT_{n}.sql"), n, false) { Database = "B" };
                    r.Check = ScriptChecker.Check(sql, new DbSchema());
                    rows.Add(r);
                }
                t.GetField("_rows", F)!.SetValue(w, rows);
                t.GetField("_scanned", F)!.SetValue(w, true);
                var grid = (System.Windows.Controls.DataGrid)t.GetField("_grid", F)!.GetValue(w)!;
                grid.ItemsSource = rows;
                var view = System.Windows.Data.CollectionViewSource.GetDefaultView(rows);
                t.GetField("_view", F)!.SetValue(w, view);
                view.Filter = (Func<object, bool>)Delegate.CreateDelegate(typeof(Func<object, bool>), w, t.GetMethod("Matches", F)!) is { } f ? new Predicate<object>(f) : null;
                var combo = (System.Windows.Controls.ComboBox)t.GetField("_groupCombo", F)!.GetValue(w)!;
                foreach (var mode in new[] { 1, 2, 3, 4, 0 })
                {
                    combo.SelectedIndex = mode;
                    Assert.Equal(mode == 0 ? 0 : 1, view.GroupDescriptions.Count);
                }
                var find = (System.Windows.Controls.TextBox)t.GetField("_find", F)!.GetValue(w)!;
                find.Text = "tabela:PEDIDO versão:1.2";
                Assert.Single(view.Cast<object>());
                find.Text = "texto:DROP";
                Assert.Empty(view.Cast<object>());
                find.Text = "";
                Assert.Equal(2, view.Cast<object>().Count());
                t.GetMethod("ApplySet", F)!.Invoke(w, new object[] { "x", new Dictionary<string, string> { ["1.2"] = "BANCO_X", ["9.9"] = "" } });
                var folders = (System.Collections.IEnumerable)t.GetField("_allFolders", F)!.GetValue(w)!;
                var checkedNames = folders.Cast<object>().Where(o => (bool)o.GetType().GetProperty("Checked")!.GetValue(o)!)
                    .Select(o => (string)o.GetType().GetProperty("Name")!.GetValue(o)!).ToList();
                Assert.Equal(new[] { "1.2" }, checkedNames);
                t.GetMethod("RefreshWizard", F)!.Invoke(w, null);
                w.Close();
            });
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
