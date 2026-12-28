using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MonitorSVN.Models;
using MonitorSVN.Services;

namespace MonitorSVN;

/// <summary>Lista as libs de cada modelo (lidas do _FechamentoArquivos.bat) e abre a inclusao e a remocao de uma lib.</summary>
public sealed class ModelosWindow : Window
{
    private const int MaxChipModels = 5;

    private readonly AppSettings _settings;
    private readonly ComboBox _templates = new();
    private readonly TextBox _filter = new() { Height = 32, VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "Procura no nome da lib (Ctrl+F). Esc limpa." };
    private readonly ListBox _list = new() { MinHeight = 120, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _empty = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center, MaxWidth = 380, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly TextBlock _folderText = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _openFolder = new() { Content = "Abrir pasta", Height = 26, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(8, 0, 0, 0) };
    private readonly Border _error = new() { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _errorText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _copyName = new() { Content = "Copiar nome", Height = 34, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _remove = new() { Content = "Remover lib…", Padding = new Thickness(16, 0, 16, 0), Height = 34, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Dictionary<string, int> _counts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _chipByModel = new(StringComparer.OrdinalIgnoreCase);
    private List<string> _libs = new();
    private bool _loadFailed;

    private readonly IEnumerable<LogEntry> _entries;

    public ModelosWindow(Window owner, AppSettings settings, IEnumerable<LogEntry> entries)
    {
        _settings = settings;
        _entries = entries;
        UiKit.StyleDialog(this, owner, "Modelos", 640);
        // redimensionavel (a lista cresce com a janela) e nunca maior que a tela
        ResizeMode = ResizeMode.CanResize;
        SizeToContent = SizeToContent.Manual;
        var work = SystemParameters.WorkArea;
        Height = Math.Min(640, work.Height - 40);
        MinHeight = Math.Min(460, Height);
        MinWidth = 540;

        foreach (var t in settings.Rules.Select(r => r.TemplateJob).Where(t => t.Length > 0).Distinct())
            _templates.Items.Add(t);

        // ---- cabecalho
        var header = UiKit.Header("Libs dos modelos", "Lidas do _FechamentoArquivos.bat de cada modelo. Incluir e remover atualiza a pasta e o job-modelo no Jenkins.");

        // ---- escolha do modelo: botoes (poucos modelos) ou lista suspensa (muitos)
        var modelRow = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        modelRow.Children.Add(Label("Modelo"));
        if (_templates.Items.Count > 0 && _templates.Items.Count <= MaxChipModels)
        {
            var wrap = new WrapPanel();
            foreach (var t in _templates.Items.Cast<string>())
            {
                var chip = new Button { Height = 30, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 4) };
                var model = t;
                chip.Click += (_, _) => _templates.SelectedItem = model;
                _chipByModel[t] = chip;
                wrap.Children.Add(chip);
            }
            modelRow.Children.Add(wrap);
        }
        else modelRow.Children.Add(_templates);

        // ---- pasta do modelo
        var folderRow = new DockPanel { Margin = new Thickness(0, 4, 0, 8), LastChildFill = true };
        DockPanel.SetDock(_openFolder, Dock.Right);
        _openFolder.Click += (_, _) => OpenFolder();
        folderRow.Children.Add(_openFolder);
        _folderText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        folderRow.Children.Add(_folderText);

        // ---- busca com contagem
        var searchRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = true };
        DockPanel.SetDock(_count, Dock.Right);
        _count.Margin = new Thickness(12, 0, 0, 0);
        _count.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        searchRow.Children.Add(_count);
        searchRow.Children.Add(_filter);

        // ---- faixa de erro
        _error.SetResourceReference(Border.BackgroundProperty, "DangerSoftBrush");
        _errorText.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        var retry = new Button { Content = "Tentar de novo", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(12, 0, 0, 0) };
        retry.Click += (_, _) => LoadLibs();
        DockPanel.SetDock(retry, Dock.Right);
        var errRow = new DockPanel { LastChildFill = true };
        errRow.Children.Add(retry);
        errRow.Children.Add(_errorText);
        _error.Child = errRow;
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_error, System.Windows.Automation.AutomationLiveSetting.Polite);

        // ---- lista
        _list.SetResourceReference(Control.BackgroundProperty, "SurfaceBrush");
        _list.MouseDoubleClick += (_, _) => CopyName();
        _list.SelectionChanged += (_, _) => UpdateButtons();
        _list.PreviewKeyDown += (_, e) =>
        {
            if (_list.SelectedItem is null) return;
            if (e.Key is Key.Delete or Key.Enter) { OpenRemoveDialog(); e.Handled = true; }
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) { CopyName(); e.Handled = true; }
        };
        _empty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var listArea = new Grid();
        listArea.Children.Add(_list);
        listArea.Children.Add(_empty);

        // ---- botoes
        var add = new Button { Content = "Incluir lib…", Padding = new Thickness(16, 0, 16, 0), Height = 34, Margin = new Thickness(0, 0, 8, 0) };
        add.SetResourceReference(StyleProperty, "PrimaryButton");
        add.Click += (_, _) => OpenAddDialog();
        _remove.Click += (_, _) => OpenRemoveDialog();
        _copyName.Click += (_, _) => CopyName();
        var close = new Button { Content = "Fechar", Width = 90, Height = 34, IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(_copyName);
        buttons.Children.Add(_remove);
        buttons.Children.Add(add);
        buttons.Children.Add(close);

        var root = new Grid { Margin = new Thickness(20) };
        for (var i = 0; i < 8; i++)
            root.RowDefinitions.Add(new RowDefinition { Height = i == 5 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        void Put(UIElement e, int row) { Grid.SetRow(e, row); root.Children.Add(e); }
        Put(header, 0);
        Put(modelRow, 1);
        Put(folderRow, 2);
        Put(searchRow, 3);
        Put(_error, 4);
        Put(listArea, 5);
        Put(_status, 6);
        Put(buttons, 7);
        Content = root;

        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_status, System.Windows.Automation.AutomationLiveSetting.Polite);
        foreach (var (el, name) in new (DependencyObject, string)[]
        {
            (_templates, "Modelo"), (_filter, "Buscar lib"), (_list, "Libs do modelo"), (_openFolder, "Abrir a pasta do modelo"),
            (_copyName, "Copiar nome da lib"), (_remove, "Remover lib selecionada"), (add, "Incluir lib nos modelos"), (close, "Fechar"), (retry, "Tentar ler a pasta de novo"),
        })
            System.Windows.Automation.AutomationProperties.SetName(el, name);

        _templates.SelectionChanged += (_, _) => { UpdateChips(); LoadLibs(); };
        _filter.TextChanged += (_, _) => ApplyFilter();
        _filter.KeyDown += (_, e) => { if (e.Key == Key.Escape && _filter.Text.Length > 0) { _filter.Clear(); e.Handled = true; } };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { _filter.Focus(); _filter.SelectAll(); e.Handled = true; }
        };
        if (_templates.Items.Count > 0) _templates.SelectedIndex = 0;
        else ShowEmptyModels();
        UpdateButtons();
        Loaded += (_, _) => { _filter.Focus(); _ = LoadCountsAsync(); };
    }

    private static TextBlock Label(string text)
    {
        var l = new TextBlock { Text = text, FontSize = 12, Margin = new Thickness(0, 10, 0, 4) };
        l.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        return l;
    }

    private string? Selected => _templates.SelectedItem as string;

    private void ShowEmptyModels()
    {
        _empty.Text = "Nenhum modelo configurado.\nInforme o job-modelo nas regras de versão, na aba Configurações.";
        _empty.Visibility = Visibility.Visible;
        _filter.IsEnabled = false;
        _openFolder.IsEnabled = false;
    }

    /// <summary>Botoes de modelo: o escolhido em destaque, com a contagem de libs quando ja foi lida.</summary>
    private void UpdateChips()
    {
        foreach (var (model, chip) in _chipByModel)
        {
            chip.Content = _counts.TryGetValue(model, out var n) ? $"{model} · {n:N0}" : model;
            if (string.Equals(model, Selected, StringComparison.OrdinalIgnoreCase)) chip.SetResourceReference(StyleProperty, "PrimaryButton");
            else chip.ClearValue(StyleProperty);
            System.Windows.Automation.AutomationProperties.SetName(chip, "Modelo " + chip.Content);
        }
    }

    /// <summary>Le a quantidade de libs de cada modelo fora da tela (pode ser pasta de rede).</summary>
    private async Task LoadCountsAsync()
    {
        foreach (var t in _templates.Items.Cast<string>().ToList())
        {
            try
            {
                var n = await Task.Run(() => TemplateLibService.ListLibs(_settings, t).Count);
                _counts[t] = n;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            UpdateChips();
        }
    }

    private void LoadLibs()
    {
        _libs = new List<string>();
        _loadFailed = false;
        _error.Visibility = Visibility.Collapsed;
        if (Selected is null) { ApplyFilter(); return; }
        var folder = TemplateLibService.TemplateFolder(_settings, Selected);
        _folderText.Text = folder;
        _folderText.ToolTip = folder;
        try
        {
            _libs = TemplateLibService.ListLibs(_settings, Selected).OrderBy(l => l, StringComparer.OrdinalIgnoreCase).ToList();
            _counts[Selected] = _libs.Count;
            _status.Text = $"{_libs.Count:N0} libs registradas neste modelo.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _loadFailed = true;
            _errorText.Text = $"Não foi possível ler a pasta do modelo ({folder}): {ex.Message}";
            _error.Visibility = Visibility.Visible;
            _status.Text = "";
        }
        UpdateChips();
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var text = _filter.Text.Trim();
        var shown = text.Length == 0 ? _libs : _libs.Where(l => l.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
        _list.Items.Clear();
        foreach (var lib in shown) _list.Items.Add(Row(lib, text));
        _count.Text = text.Length == 0 ? $"{_libs.Count:N0} libs" : $"{shown.Count:N0} de {_libs.Count:N0} libs";
        if (Selected is null) return;
        if (_loadFailed) { _empty.Visibility = Visibility.Collapsed; }
        else if (shown.Count == 0)
        {
            _empty.Text = _libs.Count == 0 ? "Este modelo ainda não tem libs registradas." : "Nenhuma lib com esse texto.\nApague a busca para ver todas.";
            _empty.Visibility = Visibility.Visible;
        }
        else _empty.Visibility = Visibility.Collapsed;
        UpdateButtons();
    }

    /// <summary>Linha da lista: nome em fonte monoespacada, com o trecho buscado em destaque.</summary>
    private static TextBlock Row(string lib, string query)
    {
        var t = new TextBlock { FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 13, Margin = new Thickness(6, 4, 6, 4), Tag = lib };
        var at = query.Length == 0 ? -1 : lib.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        if (at < 0) { t.Text = lib; return t; }
        t.Inlines.Add(new System.Windows.Documents.Run(lib[..at]));
        var hit = new System.Windows.Documents.Run(lib.Substring(at, query.Length)) { FontWeight = FontWeights.Bold };
        hit.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "PrimaryBrush");
        t.Inlines.Add(hit);
        t.Inlines.Add(new System.Windows.Documents.Run(lib[(at + query.Length)..]));
        return t;
    }

    private string? SelectedLib => (_list.SelectedItem as TextBlock)?.Tag as string;

    private void UpdateButtons()
    {
        var has = SelectedLib is not null;
        _copyName.IsEnabled = _remove.IsEnabled = has;
        var why = has ? null : "Selecione uma lib na lista";
        _remove.ToolTip = has ? "Tira a lib selecionada dos modelos escolhidos (Delete)" : why;
        _copyName.ToolTip = has ? "Copia o nome da lib (duplo clique ou Ctrl+C)" : why;
    }

    private void CopyName()
    {
        if (SelectedLib is not { } lib) return;
        try { Clipboard.SetText(lib); _status.Text = $"Nome copiado: {lib}"; }
        catch (System.Runtime.InteropServices.COMException) { _status.Text = "Não foi possível acessar a área de transferência."; }
    }

    private void OpenFolder()
    {
        if (Selected is null) return;
        var folder = TemplateLibService.TemplateFolder(_settings, Selected);
        try
        {
            if (!Directory.Exists(folder)) { _status.Text = "A pasta do modelo não existe: " + folder; return; }
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _status.Text = "Não foi possível abrir a pasta: " + ex.Message;
        }
    }

    private void OpenRemoveDialog()
    {
        if (SelectedLib is not { } lib)
        {
            _status.Text = "Selecione, na lista, a lib que deseja remover.";
            return;
        }
        var dialog = new RemoverLibWindow(this, _settings, lib, _templates.Items.Cast<string>().ToList(), Selected, _entries);
        if (dialog.ShowDialog() == true || dialog.Applied) LoadLibs();
    }

    private void OpenAddDialog()
    {
        var dialog = new IncluirLibWindow(this, _settings, _templates.Items.Cast<string>().ToList(), Selected, _entries);
        if (dialog.ShowDialog() == true || dialog.Applied) LoadLibs();
    }
}
