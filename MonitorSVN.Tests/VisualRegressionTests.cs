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

/// <summary>Vistos na Conferencia de DDL: titulo preto no tema escuro, "_" sumindo e previa de uma linha so.</summary>
public class ExpanderAndTextBoxTests
{
    /// <summary>Monta o controle numa janela com o tema escuro, na mesma thread, e confere depois do layout.</summary>
    private static void InDarkWindow<T>(Func<T> create, Action<T> check) where T : FrameworkElement
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                var w = new Window { Width = 600, Height = 500, ShowActivated = false };
                foreach (var theme in new[] { "Dark", "Controls" })
                    w.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/MonitorSVN;component/Themes/{theme}.xaml", UriKind.Relative) });
                var content = create();
                var panel = new StackPanel();
                panel.Children.Add(content);
                w.Content = panel;
                w.Show();
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                check(content);
                w.Close();
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    private static IEnumerable<DependencyObject> Tree(DependencyObject root)
    {
        yield return root;
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var d in Tree(System.Windows.Media.VisualTreeHelper.GetChild(root, i))) yield return d;
    }

    private static string? ColorOf(System.Windows.Media.Brush brush) => (brush as System.Windows.Media.SolidColorBrush)?.Color.ToString();

    [Fact]
    public void Expander_header_is_light_on_dark_and_keeps_underscores() =>
        InDarkWindow(() => new Expander { Header = "Ver script: BANCO_AUTCOM.sql" }, exp =>
        {
            var texts = Tree(exp).OfType<TextBlock>().Where(t => t.Text.Contains("BANCO")).ToList();
            var accessKey = Tree(exp).OfType<AccessText>().Any();
            Assert.True(!accessKey && texts.Count > 0 && texts.All(t => ColorOf(t.Foreground) == "#FFE6EAF0"),
                $"atalho={accessKey}; " + string.Join(" | ", texts.Select(t => $"{t.Text} {ColorOf(t.Foreground)}")));
        });

    [Fact]
    public void Multiline_text_box_grows_with_its_content() =>
        InDarkWindow(() => new TextBox { AcceptsReturn = true, MaxHeight = 280, Text = string.Join("\n", Enumerable.Repeat("linha", 30)) },
            box => Assert.True(box.ActualHeight > 200, $"altura {box.ActualHeight:0}"));
}
