using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Xunit;

namespace MonitorSVN.Tests;

public class AccessibilityTests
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

    // ------------------------------------------------------------------ atalhos

    [Theory]
    [InlineData(Key.F5, ModifierKeys.None, ShortcutAction.ForceScan)]
    [InlineData(Key.F1, ModifierKeys.None, ShortcutAction.About)]
    [InlineData(Key.F, ModifierKeys.Control, ShortcutAction.Search)]
    [InlineData(Key.D1, ModifierKeys.Control, ShortcutAction.TabMonitor)]
    [InlineData(Key.D2, ModifierKeys.Control, ShortcutAction.TabSettings)]
    [InlineData(Key.E, ModifierKeys.Control, ShortcutAction.ErrorsOnly)]
    [InlineData(Key.L, ModifierKeys.Control, ShortcutAction.ClearFilters)]
    [InlineData(Key.C, ModifierKeys.Control | ModifierKeys.Shift, ShortcutAction.OpenConsultaSvn)]
    [InlineData(Key.S, ModifierKeys.Control | ModifierKeys.Shift, ShortcutAction.OpenScripts)]
    [InlineData(Key.D, ModifierKeys.Control | ModifierKeys.Shift, ShortcutAction.OpenDdl)]
    [InlineData(Key.A, ModifierKeys.Control | ModifierKeys.Shift, ShortcutAction.OpenNotices)]
    [InlineData(Key.OemPlus, ModifierKeys.Control, ShortcutAction.ZoomIn)]
    [InlineData(Key.OemMinus, ModifierKeys.Control, ShortcutAction.ZoomOut)]
    [InlineData(Key.D0, ModifierKeys.Control, ShortcutAction.ZoomReset)]
    public void Shortcuts_resolve(Key key, ModifierKeys mods, ShortcutAction expected) =>
        Assert.Equal(expected, Shortcuts.Resolve(key, mods));

    [Theory]
    [InlineData(Key.F, ModifierKeys.None)]               // digitar a letra nao dispara nada
    [InlineData(Key.C, ModifierKeys.Control)]            // Ctrl+C continua sendo copiar
    [InlineData(Key.V, ModifierKeys.Control)]
    [InlineData(Key.S, ModifierKeys.Control)]
    [InlineData(Key.F5, ModifierKeys.Control)]
    [InlineData(Key.F, ModifierKeys.Control | ModifierKeys.Alt)]
    public void Shortcuts_do_not_steal_normal_typing_or_copy_paste(Key key, ModifierKeys mods) =>
        Assert.Null(Shortcuts.Resolve(key, mods));

    [Fact]
    public void Shortcut_help_lists_every_gesture_once()
    {
        var gestures = Shortcuts.Help.Select(h => h.Gesture).ToList();
        Assert.Equal(gestures.Count, gestures.Distinct().Count());
        Assert.Contains(gestures, g => g == "F5");
    }

    // ------------------------------------------------------------------ nomes para leitor de tela

    [Fact]
    public void Icon_only_buttons_take_their_tooltip_and_fields_take_the_label_before_them()
    {
        Sta(() =>
        {
            var panel = new StackPanel();
            var label = new TextBlock { Text = "URL do repositório SVN" };
            var box = new TextBox();
            var icon = new Button { Content = "\uE710", ToolTip = "Incluir diretório/versão\nsegunda linha" };
            var text = new Button { Content = "Salvar" };
            var named = new TextBox();
            AutomationProperties.SetName(named, "Meu nome");
            foreach (UIElement e in new UIElement[] { label, box, icon, text, named }) panel.Children.Add(e);

            A11y.Apply(panel);

            Assert.Equal("URL do repositório SVN", AutomationProperties.GetName(box));
            Assert.Equal("Incluir diretório/versão", AutomationProperties.GetName(icon));
            Assert.Equal("", AutomationProperties.GetName(text));          // botao com texto ja e lido pelo conteudo
            Assert.Equal("Meu nome", AutomationProperties.GetName(named)); // nome ja definido nao e sobrescrito
        });
    }

    [Fact]
    public void Grid_fields_use_the_label_in_the_same_column_one_row_up()
    {
        Sta(() =>
        {
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition());
            grid.RowDefinitions.Add(new RowDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            var l = new TextBlock { Text = "Motivo (opcional):" };
            var f = new TextBox();
            Grid.SetColumn(l, 1); Grid.SetColumn(f, 1); Grid.SetRow(f, 1);
            grid.Children.Add(l);
            grid.Children.Add(f);
            A11y.Apply(grid);
            Assert.Equal("Motivo (opcional)", AutomationProperties.GetName(f));
        });
    }

    [Fact]
    public void UiScale_is_clamped_and_applied_to_the_window_content()
    {
        Sta(() =>
        {
            try
            {
                UiKit.SetScale(9);
                Assert.Equal(UiKit.MaxScale, UiKit.Scale);
                UiKit.SetScale(0.2);
                Assert.Equal(UiKit.MinScale, UiKit.Scale);
                UiKit.SetScale(1.2);
                var w = new Window { Content = new Grid() };
                UiKit.ApplyScale(w);
                var t = Assert.IsType<System.Windows.Media.ScaleTransform>(((FrameworkElement)w.Content).LayoutTransform);
                Assert.Equal(1.2, t.ScaleX);
            }
            finally { UiKit.SetScale(1.0); }
        });
    }

    // ------------------------------------------------------------------ contraste (WCAG AA: 4,5:1)

    private static Dictionary<string, string> Palette(string theme)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MonitorSVN.Wpf", "Themes", theme + ".xaml"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var text = File.ReadAllText(Path.Combine(dir!.FullName, "MonitorSVN.Wpf", "Themes", theme + ".xaml"));
        return Regex.Matches(text, "x:Key=\"(\\w+Brush)\" Color=\"(#[0-9A-Fa-f]{6})\"").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
    }

    private static double Luminance(string hex)
    {
        double C(int i)
        {
            var v = int.Parse(hex.AsSpan(i, 2), NumberStyles.HexNumber) / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * C(1) + 0.7152 * C(3) + 0.0722 * C(5);
    }

    private static double Contrast(string a, string b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        if (la < lb) (la, lb) = (lb, la);
        return (la + 0.05) / (lb + 0.05);
    }

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Text_colors_meet_AA_contrast_on_the_surfaces_they_are_drawn_on(string theme)
    {
        var p = Palette(theme);
        var pairs = new[]
        {
            ("TextBrush", "SurfaceBrush"), ("TextBrush", "SurfaceAltBrush"), ("TextBrush", "BgBrush"),
            ("TextMutedBrush", "SurfaceBrush"), ("TextMutedBrush", "SurfaceAltBrush"), ("TextMutedBrush", "BgBrush"),
            ("TextMutedBrush", "HoverBrush"), ("TextMutedBrush", "NeutralSoftBrush"),
            ("OnPrimaryBrush", "PrimaryBrush"),
            ("SuccessBrush", "SuccessSoftBrush"), ("WarningBrush", "WarningSoftBrush"), ("DangerBrush", "DangerSoftBrush"), ("NeutralBrush", "NeutralSoftBrush"),
            ("SuccessBrush", "SurfaceBrush"), ("WarningBrush", "SurfaceBrush"), ("DangerBrush", "SurfaceBrush"),
        };
        foreach (var (fg, bg) in pairs)
            Assert.True(Contrast(p[fg], p[bg]) >= 4.5, $"{theme}: {fg} sobre {bg} = {Contrast(p[fg], p[bg]):0.00}");
    }
}
