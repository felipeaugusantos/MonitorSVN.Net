using System.Windows;
using MonitorSVN.Models;
using Xunit;

namespace MonitorSVN.Tests;

public class DdlWindowTests
{
    [Fact]
    public void Window_builds_shows_and_loads_empty_tracking()
    {
        Exception? error = null;
        var dir = Path.Combine(Path.GetTempPath(), "msvn_ddlw_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var t = new Thread(() =>
        {
            try
            {
                var w = new DdlWindow(null!, new AppSettings(), dir);
                w.Measure(new Size(1020, 800));
                w.Arrange(new Rect(0, 0, 1020, 800));
                w.UpdateLayout();
                Assert.Equal("Conferência de DDL", w.Title);
                w.ShowActivated = false;
                w.Show();
                // deixa o Loaded rodar (le o acompanhamento, que esta vazio)
                var frame = new System.Windows.Threading.DispatcherFrame();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
                System.Windows.Threading.Dispatcher.PushFrame(frame);
                w.Close();
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        try { Directory.Delete(dir, true); } catch (IOException) { }
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    [Fact]
    public void Loaded_rows_group_filter_and_summarise()
    {
        Exception? error = null;
        var dir = Path.Combine(Path.GetTempPath(), "msvn_ddlw_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var t = new Thread(() =>
        {
            try
            {
                var w = new DdlWindow(null!, new AppSettings(), dir);
                w.Measure(new Size(1400, 900));
                w.Arrange(new Rect(0, 0, 1400, 900));
                w.UpdateLayout();
                const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var type = typeof(DdlWindow);
                var rowType = type.GetNestedType("TrackRow", System.Reflection.BindingFlags.NonPublic)!;
                var listType = typeof(List<>).MakeGenericType(rowType);
                var list = (System.Collections.IList)Activator.CreateInstance(listType)!;
                foreach (var (req, ver, db, author, days) in new[] { (1, "48.2", "B1", "ana", 10), (2, "48.2", "B2", "", 1), (3, "48.3", "B1", "bia", 0) })
                    list.Add(Activator.CreateInstance(rowType, req, ver, db, new List<string> { "PEDIDO" }, author, "x", "pasta", DateTime.Now.AddDays(-days))!);
                type.GetField("_pendingRows", F)!.SetValue(w, list);
                type.GetMethod("UpdateHeadline", F)!.Invoke(w, null);
                var headline = (System.Windows.Controls.TextBlock)type.GetField("_headline", F)!.GetValue(w)!;
                Assert.StartsWith("3 não aplicados em 2 bancos · o mais antigo tem 10 dias", headline.Text);
                var grid = (System.Windows.Controls.DataGrid)type.GetField("_pendingGrid", F)!.GetValue(w)!;
                type.GetMethod("ReapplyRows", F)!.Invoke(w, null);
                Assert.Equal(3, grid.Items.Count);
                var search = (System.Windows.Controls.TextBox)type.GetField("_pendingSearch", F)!.GetValue(w)!;
                search.Text = "banco:B1 autor:ana";
                Assert.Equal(1, grid.Items.Count);
                search.Text = "";
                var group = (System.Windows.Controls.ComboBox)type.GetField("_pendingGroup", F)!.GetValue(w)!;
                foreach (var mode in new[] { 1, 2, 3, 0 })
                {
                    group.SelectedIndex = mode;
                    Assert.Equal(3, grid.Items.Count);
                    Assert.Equal(mode == 0 ? 0 : 1, grid.Items.GroupDescriptions.Count);
                }
                // uma coluna estica (Objetos); as outras tem largura fixa
                Assert.Contains(grid.Columns, c => c.Width.IsStar);
                // os botoes de copiar e exportar ficam num menu so
                var more = (System.Windows.Controls.Button)type.GetField("_pendingMore", F)!.GetValue(w)!;
                Assert.Contains("Copiar e exportar", (string)more.Content);
                // sem linhas entre os requisitos; "Limpar filtros" aparece quando a busca esvazia a tabela
                var pendingGrid = (System.Windows.Controls.DataGrid)type.GetField("_pendingGrid", F)!.GetValue(w)!;
                Assert.Equal(System.Windows.Controls.DataGridGridLinesVisibility.None, pendingGrid.GridLinesVisibility);
                var finder = (System.Windows.Controls.TextBox)type.GetField("_pendingSearch", F)!.GetValue(w)!;
                var clear = (System.Windows.Controls.Button)type.GetField("_pendingClear", F)!.GetValue(w)!;
                finder.Text = "nada-disso-existe";
                Assert.Equal(System.Windows.Visibility.Visible, clear.Visibility);
                clear.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal("", finder.Text);
                Assert.Equal(System.Windows.Visibility.Collapsed, clear.Visibility);
                // a dica do campo some quando ha texto
                var reqBox = (System.Windows.Controls.TextBox)type.GetField("_req", F)!.GetValue(w)!;
                var hint = (System.Windows.Controls.TextBlock)type.GetField("_reqHint", F)!.GetValue(w)!;
                reqBox.Text = "123";
                Assert.Equal(System.Windows.Visibility.Collapsed, hint.Visibility);
                reqBox.Text = "";
                Assert.Equal(System.Windows.Visibility.Visible, hint.Visibility);
                w.Close();
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        try { Directory.Delete(dir, true); } catch (IOException) { }
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }
}
