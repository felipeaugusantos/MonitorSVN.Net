using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DdlCore = global::DdlMonitor;
using MonitorSVN.Models;
using MonitorSVN.Services;

namespace MonitorSVN;

/// <summary>
/// Conferência de DDL: explica, só lendo, o que o monitor faz com um requisito (commits, DDL, banco, pendências) e permite
/// ignorar um requisito (ou só uma pasta de versão) quando o aviso é falso. Ignorar só mexe no estado do monitor, nunca nos bancos.
/// </summary>
public sealed class DdlWindow : Window
{
    private const string AllFolders = "Todas as pastas";

    private readonly AppSettings _settings;
    private readonly string _dataFolder;
    private readonly TextBox _req = new() { Width = 120, Height = 32, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Número do requisito (Req.)" };
    private readonly ComboBox _folder = new() { Height = 32, IsEditable = true, MinWidth = 260 };
    private readonly TextBox _note = new() { Height = 32, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Motivo (opcional), só para lembrar depois" };
    private readonly Button _explain = new() { Content = "Explicar", Width = 100, Height = 32, IsDefault = true, Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _ignore = new() { Content = "Ignorar", Width = 100, Height = 32, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBox _output = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, FontFamily = new System.Windows.Media.FontFamily("Consolas"),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        Height = double.NaN, VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 12, 0, 0)
    };
    private readonly ListBox _ignored = new() { Height = 96 };
    private readonly Button _remove = new() { Content = "Voltar a conferir", Height = 32, Padding = new Thickness(14, 0, 14, 0), IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private List<DdlCore.State.IgnoreRule> _rules = [];
    private CancellationTokenSource? _cts;

    public DdlWindow(Window owner, AppSettings settings, string dataFolder)
    {
        _settings = settings;
        _dataFolder = dataFolder;
        Title = "Conferência de DDL";
        Width = 1020;
        Height = 800;
        MinWidth = 760;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "SurfaceBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        ThemeManager.Attach(this);

        _folder.Items.Add(AllFolders);
        foreach (var d in DdlWatch.FolderUrls(settings)) _folder.Items.Add(d.TrimEnd('/').Split('/').Last());
        _folder.SelectedIndex = 0;
        _folder.ToolTip = "Ignorar vale para todas as pastas ou só para a pasta de versão escolhida. Explicar sempre olha todas.";
        _explain.SetResourceReference(StyleProperty, "PrimaryButton");
        _explain.Click += async (_, _) => await ExplainAsync();
        _ignore.Click += async (_, _) => await IgnoreAsync();
        _remove.Click += async (_, _) => await UnignoreAsync();
        _ignored.SelectionChanged += (_, _) => _remove.IsEnabled = _ignored.SelectedIndex >= 0;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

        var close = new Button { Content = "Fechar", Width = 90, Height = 34, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => Close();

        // cabecalho
        var title = new TextBlock { Text = "Conferência de DDL", FontSize = 22, FontWeight = FontWeights.SemiBold };
        var subtitle = new TextBlock { Text = "Veja por que um requisito foi (ou não foi) avisado e ignore alarmes falsos. Somente leitura: nenhum banco é alterado.", Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
        subtitle.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        header.Children.Add(title);
        header.Children.Add(subtitle);

        // formulario em cartao: cada campo com seu rotulo
        var form = new Grid();
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _folder.Margin = new Thickness(12, 0, 0, 0);
        _note.Margin = new Thickness(12, 0, 0, 0);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0) };
        _explain.Margin = new Thickness(0);
        _ignore.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(_explain);
        buttons.Children.Add(_ignore);
        var l1 = FieldLabel("Requisito"); var l2 = FieldLabel("Pasta de versão (para Ignorar)"); var l3 = FieldLabel("Motivo (opcional)");
        l2.Margin = new Thickness(12, 0, 0, 4); l3.Margin = new Thickness(12, 0, 0, 4);
        Place(form, l1, 0, 0); Place(form, l2, 1, 0); Place(form, l3, 2, 0);
        Place(form, _req, 0, 1); Place(form, _folder, 1, 1); Place(form, _note, 2, 1); Place(form, buttons, 3, 1);

        // resultado
        var outTitle = FieldLabel("Resultado da análise");
        var outPanel = new DockPanel();
        DockPanel.SetDock(outTitle, Dock.Top);
        outPanel.Children.Add(outTitle);
        outPanel.Children.Add(_output);
        _output.Margin = new Thickness(0);

        // ignorados
        var ignTitle = FieldLabel("Requisitos ignorados");
        var ignPanel = new StackPanel();
        ignPanel.Children.Add(ignTitle);
        ignPanel.Children.Add(_ignored);
        ignPanel.Children.Add(_remove);

        // rodape: status a esquerda, Fechar a direita
        var footer = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _status.Margin = new Thickness(0, 0, 12, 0);
        _status.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(close, 1);
        footer.Children.Add(_status);
        footer.Children.Add(close);

        var root = new Grid { Margin = new Thickness(24, 20, 24, 20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var formCard = Card(form, new Thickness(0, 0, 0, 12));
        var outCard = Card(outPanel, new Thickness(0, 0, 0, 12));
        var ignCard = Card(ignPanel, new Thickness(0));
        Grid.SetRow(formCard, 1);
        Grid.SetRow(outCard, 2);
        Grid.SetRow(ignCard, 3);
        Grid.SetRow(footer, 4);
        root.Children.Add(header);
        root.Children.Add(formCard);
        root.Children.Add(outCard);
        root.Children.Add(ignCard);
        root.Children.Add(footer);
        Content = root;

        _req.KeyDown += (_, e) => { if (e.Key == Key.Enter) e.Handled = true; };
        Loaded += async (_, _) => { _req.Focus(); await RefreshIgnoredAsync(); SetStatus("Digite o número do requisito e clique em Explicar. Só lê: não grava nada e não altera bancos."); };
        Closed += (_, _) => _cts?.Cancel();
    }

    private static TextBlock FieldLabel(string text)
    {
        var t = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        return t;
    }

    private static void Place(Grid g, UIElement e, int col, int row)
    {
        Grid.SetColumn(e, col);
        Grid.SetRow(e, row);
        g.Children.Add(e);
    }

    private static Border Card(UIElement child, Thickness margin)
    {
        var b = new Border { Padding = new Thickness(16), Margin = margin, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Child = child };
        b.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
        b.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        return b;
    }

    /// <summary>Preenche o requisito e ja explica (usado pelos avisos da central).</summary>
    public void ExplainReq(int req)
    {
        _req.Text = req.ToString();
        Activate();
        _ = ExplainAsync();
    }

    private void SetStatus(string text) => _status.Text = text;

    private bool TryReq(out int req)
    {
        if (int.TryParse(_req.Text.Trim().Replace("Req.", "", StringComparison.OrdinalIgnoreCase).Trim(), out req) && req > 0) return true;
        SetStatus("Informe o número do requisito (só dígitos).");
        return false;
    }

    private string? FolderChoice()
    {
        var t = _folder.Text.Trim();
        return t.Length == 0 || t.Equals(AllFolders, StringComparison.OrdinalIgnoreCase) ? null : t;
    }

    private async Task ExplainAsync()
    {
        if (!TryReq(out var req)) return;
        if (!DdlWatch.IsReady(_settings)) { SetStatus("Configure o SVN e o MySQL e deixe a conferência de DDL ligada para explicar."); return; }
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _explain.IsEnabled = false;
        _output.Text = "";
        SetStatus("Consultando SVN, Diário e MySQL…");
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            _output.Text = await DdlWatch.ExplainAsync(_settings, _dataFolder, req, ct);
            SetStatus("Pronto. Se o alerta for falso, clique em Ignorar.");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLog.Warn("Explicar req falhou.", ex);
            SetStatus("Não foi possível explicar: " + ex.Message);
        }
        finally
        {
            Mouse.OverrideCursor = null;
            _explain.IsEnabled = true;
        }
    }

    private async Task IgnoreAsync()
    {
        if (!TryReq(out var req)) return;
        try
        {
            await DdlWatch.IgnoreAsync(_dataFolder, req, FolderChoice(), _note.Text, CancellationToken.None);
            AppLog.Info($"DDL: req {req} ignorado ({FolderChoice() ?? "todas as pastas"}).");
            SetStatus($"Req {req} ignorado ({FolderChoice() ?? "todas as pastas"}). Não será mais conferido nem avisado.");
            await RefreshIgnoredAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn("Ignorar req falhou.", ex);
            SetStatus("Não foi possível ignorar: " + ex.Message);
        }
    }

    private async Task UnignoreAsync()
    {
        if (_ignored.SelectedIndex < 0 || _ignored.SelectedIndex >= _rules.Count) return;
        var r = _rules[_ignored.SelectedIndex];
        try
        {
            await DdlWatch.UnignoreAsync(_dataFolder, r.Req, r.Folder, CancellationToken.None);
            SetStatus($"Req {r.Req} volta a ser conferido na próxima varredura.");
            await RefreshIgnoredAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn("Voltar a conferir falhou.", ex);
            SetStatus("Não foi possível alterar: " + ex.Message);
        }
    }

    private async Task RefreshIgnoredAsync()
    {
        try { _rules = await DdlWatch.ListIgnoredAsync(_dataFolder, CancellationToken.None); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException) { SetStatus("Não foi possível ler a lista de ignorados: " + ex.Message); return; }
        _ignored.Items.Clear();
        foreach (var r in _rules)
            _ignored.Items.Add($"Req {r.Req}  ·  {r.Folder ?? AllFolders}  ·  desde {r.Date.LocalDateTime:dd/MM/yyyy}" + (r.Note.Length > 0 ? "  ·  " + r.Note : ""));
    }
}
