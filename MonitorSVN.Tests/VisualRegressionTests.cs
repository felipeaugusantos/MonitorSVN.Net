using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MonitorSVN.Models;
using Xunit;

namespace MonitorSVN.Tests;

/// <summary>Problemas visuais vistos nas capturas das janelas.</summary>
public class VisualRegressionTests
{
    private static void Sta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    [Theory]
    [InlineData(typeof(ConsultaSvnWindow))]
    [InlineData(typeof(ScriptsWindow))]
    public void Empty_table_keeps_column_widths(Type type) => Sta(() =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "msvn_cols_" + Guid.NewGuid().ToString("N"));
        Window w = type == typeof(ConsultaSvnWindow)
            ? new ConsultaSvnWindow(null!, new AppSettings(), () => Array.Empty<LogEntry>(), _ => null, dir)
            : new ScriptsWindow(null!, new AppSettings(), () => { }, new Services.ScriptsRunStore(dir));
        w.ShowActivated = false;
        w.Show();
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
        var grid = (DataGrid)type.GetField("_grid", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(w)!;
        var narrow = grid.Columns.Where(c => c.Visibility == Visibility.Visible && c.Width.IsAbsolute && c.ActualWidth < c.Width.Value - 1)
            .Select(c => $"{c.Header}: {c.ActualWidth:0} de {c.Width.Value:0}").ToList();
        // HeaderStyle = null numa coluna descarta o estilo da grade e volta o cabecalho claro do sistema
        narrow.AddRange(grid.Columns.Where(c => c.ReadLocalValue(DataGridColumn.HeaderStyleProperty) is null)
            .Select(c => $"{c.Header}: sem o estilo de cabecalho"));
        // a coluna elastica tambem nao pode sumir
        narrow.AddRange(grid.Columns.Where(c => c.Visibility == Visibility.Visible && c.Width.IsStar && c.ActualWidth < 159)
            .Select(c => $"{c.Header} (elastica): {c.ActualWidth:0}"));
        if (w is ConsultaSvnWindow)
        {
            // chegando linhas, as larguras continuam
            grid.ItemsSource = new[] { new Services.SvnCommitRow(1, DateTime.Now, "ana", "379.48", "msg") };
            var again = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => again.Continue = false));
            Dispatcher.PushFrame(again);
            narrow.AddRange(grid.Columns.Where(c => c.Visibility == Visibility.Visible && c.Width.IsAbsolute && c.ActualWidth < c.Width.Value - 1)
                .Select(c => $"com linhas, {c.Header}: {c.ActualWidth:0} de {c.Width.Value:0}"));
        }
        w.Close();
        Assert.True(narrow.Count == 0, $"grade {grid.ActualWidth:0}px; " + string.Join(", ", narrow));
    });

    [Fact]
    public void Theme_has_flat_grid_header() => Sta(() =>
    {
        var controls = new ResourceDictionary { Source = new Uri("/MonitorSVN;component/Themes/Controls.xaml", UriKind.Relative) };
        Assert.True(controls.Contains("FlatHeaderTemplate"), "o cabecalho padrao do sistema fica claro na coluna ordenada");
    });

    [Fact]
    public void Theme_styles_toggle_buttons() => Sta(() =>
    {
        var controls = new ResourceDictionary { Source = new Uri("/MonitorSVN;component/Themes/Controls.xaml", UriKind.Relative) };
        Assert.True(controls.Contains(typeof(System.Windows.Controls.Primitives.ToggleButton)),
            "sem estilo de ToggleButton o botao de mostrar senha fica claro no tema escuro");
    });
}
