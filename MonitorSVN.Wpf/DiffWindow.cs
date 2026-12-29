using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using MonitorSVN.Models;
using MonitorSVN.Services;
using static MonitorSVN.UiKit;

namespace MonitorSVN;

/// <summary>"Ver alteracoes": mostra o que um commit mudou (svn diff -c REVISAO), colorido e so para leitura. Nada e gravado.</summary>
public sealed class DiffWindow : Window
{
    private readonly AppSettings _settings;
    private readonly string _label;
    private readonly Func<SvnClient, CancellationToken, Task<string>> _loader;
    private readonly TextBlock _stats = new() { FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly ProgressBar _progress = new() { Height = 3, IsIndeterminate = true, Margin = new Thickness(0, 8, 0, 0) };
    private readonly ListBox _list = new() { FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12, BorderThickness = new Thickness(1),
        Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Button _copy = new() { Content = "Copiar tudo", Height = 30, Padding = new Thickness(14, 0, 14, 0), IsEnabled = false };
    private readonly CancellationTokenSource _cts = new();
    private string _raw = "";

    public DiffWindow(Window owner, AppSettings settings, SvnCommitRow row)
        : this(owner, settings, $"Alterações da r{row.Revision}", $"{row.Author} · {row.TimestampText} · {row.MessageFirstLine}",
            (svn, ct) => svn.DiffAsync(settings.SvnUrl, row.Revision, ct), "r" + row.Revision) { }

    /// <summary>O diff de um arquivo só do commit (clique duplo no arquivo, na Consulta SVN).</summary>
    public static DiffWindow ForFile(Window owner, AppSettings settings, SvnCommitRow row, FileChange file) =>
        new(owner, settings, $"Alterações da r{row.Revision}: {System.IO.Path.GetFileName(file.Path)}", $"{file.Path} · {row.Author} · {row.TimestampText}",
            (svn, ct) => svn.DiffFileAsync(settings.SvnUrl, row.Revision, file.Path, file.Action, ct), $"r{row.Revision} {file.Path}");

    /// <summary>Tudo o que mudou depois da revisão menor até a maior, inclusive (diff acumulado entre dois commits).</summary>
    public static DiffWindow ForRange(Window owner, AppSettings settings, SvnCommitRow a, SvnCommitRow b)
    {
        var (low, high) = a.Revision <= b.Revision ? (a, b) : (b, a);
        return new(owner, settings, $"Alterações de r{low.Revision} a r{high.Revision}",
            $"Tudo o que mudou depois da r{low.Revision} até a r{high.Revision}, inclusive · {low.Author} → {high.Author}",
            (svn, ct) => svn.DiffRangeAsync(settings.SvnUrl, low.Revision, high.Revision, ct), $"r{low.Revision}:r{high.Revision}");
    }

    private DiffWindow(Window owner, AppSettings settings, string title, string subtitle, Func<SvnClient, CancellationToken, Task<string>> loader, string label)
    {
        _settings = settings;
        _loader = loader;
        _label = label;
        StyleTool(this, title, 1000, 680, 640, 400);
        if (owner is not null) Owner = owner;

        var head = Header(title, subtitle);
        _stats.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _note.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

        var itemFactory = new FrameworkElementFactory(typeof(TextBlock));
        itemFactory.SetBinding(TextBlock.TextProperty, new Binding(nameof(DiffLine.Text)));
        itemFactory.SetValue(TextBlock.PaddingProperty, new Thickness(8, 0, 8, 0));
        itemFactory.SetValue(TextBlock.TextWrappingProperty, TextWrapping.NoWrap);
        var tpl = new DataTemplate { VisualTree = itemFactory };
        void Tint(DiffKind kind, string? bg, string? fg, bool bold = false)
        {
            var t = new DataTrigger { Binding = new Binding(nameof(DiffLine.Kind)), Value = kind };
            if (bg is not null) t.Setters.Add(new Setter(TextBlock.BackgroundProperty, new DynamicResourceExtension(bg)));
            if (fg is not null) t.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension(fg)));
            if (bold) t.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
            tpl.Triggers.Add(t);
        }
        Tint(DiffKind.Add, "SuccessSoftBrush", "SuccessBrush");
        Tint(DiffKind.Remove, "DangerSoftBrush", "DangerBrush");
        Tint(DiffKind.Hunk, "PrimarySoftBrush", "PrimaryBrush");
        Tint(DiffKind.File, "SurfaceAltBrush", "TextBrush", true);
        Tint(DiffKind.Meta, null, "TextMutedBrush");
        _list.ItemTemplate = tpl;
        _list.ItemContainerStyle = ContainerStyle();
        _list.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        _list.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        _list.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
        VirtualizingPanel.SetIsVirtualizing(_list, true);
        System.Windows.Automation.AutomationProperties.SetName(_list, "Linhas alteradas pelo commit");
        System.Windows.Automation.AutomationProperties.SetName(_copy, "Copiar o diff inteiro");

        var close = CloseButton(this);
        var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = false };
        DockPanel.SetDock(close, Dock.Right);
        _copy.Margin = new Thickness(0, 0, 8, 0);
        DockPanel.SetDock(_copy, Dock.Right);
        footer.Children.Add(close);
        footer.Children.Add(_copy);

        var root = new Grid { Margin = new Thickness(20) };
        for (var i = 0; i < 5; i++) root.RowDefinitions.Add(new RowDefinition { Height = i == 3 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        head.Margin = new Thickness(0);
        Place(root, head, 0, 0);
        Place(root, _stats, 0, 1);
        var mid = new StackPanel { Children = { _progress, _note } };
        Place(root, mid, 0, 2);
        _list.Margin = new Thickness(0, 8, 0, 0);
        Place(root, _list, 0, 3);
        Place(root, footer, 0, 4);
        Content = root;

        _copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(_raw); _stats.Text += "  ·  copiado"; }
            catch (System.Runtime.InteropServices.COMException) { _note.Text = "Não foi possível acessar a área de transferência."; _note.Visibility = Visibility.Visible; }
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && _list.SelectedItems.Count > 0)
            { try { Clipboard.SetText(string.Join(Environment.NewLine, _list.SelectedItems.Cast<DiffLine>().Select(l => l.Text))); } catch (System.Runtime.InteropServices.COMException) { } e.Handled = true; } };
        _list.SelectionMode = SelectionMode.Extended;
        Loaded += async (_, _) => await LoadAsync();
        Closed += (_, _) => _cts.Cancel();
    }

    private static Style ContainerStyle()
    {
        var s = new Style(typeof(ListBoxItem));
        s.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        s.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        s.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0)));
        return s;
    }

    private async Task LoadAsync()
    {
        _stats.Text = "Lendo as alterações no SVN…";
        try
        {
            _raw = await _loader(new SvnClient(_settings.SvnExecutable), _cts.Token);
            var d = SvnView.ParseDiff(_raw);
            _progress.Visibility = Visibility.Collapsed;
            if (d.TotalLines == 0)
            {
                _stats.Text = "Sem alterações de texto";
                _note.Text = "O SVN não trouxe linhas alteradas (commit só de propriedades, arquivos binários ou pastas).";
                _note.Visibility = Visibility.Visible;
                return;
            }
            _list.ItemsSource = d.Lines;
            _copy.IsEnabled = true;
            _stats.Text = $"{d.Files:N0} arquivo{(d.Files == 1 ? "" : "s")} · +{d.Added:N0} −{d.Removed:N0} linhas";
            if (d.Truncated)
            {
                _note.Text = $"Mostrando as primeiras {d.Lines.Count:N0} de {d.TotalLines:N0} linhas. \"Copiar tudo\" leva o diff inteiro.";
                _note.Visibility = Visibility.Visible;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            AppLog.Warn($"svn diff de {_label} falhou.", ex);
            _progress.Visibility = Visibility.Collapsed;
            _stats.Text = "Não foi possível ler as alterações";
            _note.Text = ex.Message;
            _note.Visibility = Visibility.Visible;
        }
    }
}
