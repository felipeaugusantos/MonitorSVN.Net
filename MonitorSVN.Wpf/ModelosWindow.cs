using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MonitorSVN.Models;
using MonitorSVN.Services;

namespace MonitorSVN;

/// <summary>
/// Lista as libs de cada modelo (lidas do _FechamentoArquivos.bat) e abre a inclusao e a remocao de uma lib.
/// Esta janela so le as pastas dos modelos; quem grava e a janela de incluir/remover, com confirmacao e backup.
/// </summary>
public sealed class ModelosWindow : Window
{
    private const int MaxChipModels = 5;

    // tamanho e posicao lembrados so enquanto o app esta aberto
    private static double s_w, s_h, s_left = double.NaN, s_top;

    private sealed record RowTag(string Lib, bool Ghost);

    private readonly AppSettings _settings;
    private readonly IEnumerable<LogEntry> _entries;
    private readonly ComboBox _templates = new();
    private readonly TextBox _filter = new() { Height = 32, VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "Procura no nome da lib; várias palavras = todas precisam aparecer (Ctrl+F). Esc limpa; ↓ vai para a lista." };
    private readonly Button _clearFilter = new() { Content = "✕", Width = 32, Height = 32, MinHeight = 0, Padding = new Thickness(0), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Limpar a busca (Esc)", Visibility = Visibility.Collapsed };
    private readonly Button _history = new() { Content = "Recentes ▾", Height = 32, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Últimas buscas desta sessão", IsEnabled = false };
    private readonly ListBox _list = new() { MinHeight = 120, HorizontalContentAlignment = HorizontalAlignment.Stretch, SelectionMode = SelectionMode.Extended };
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _empty = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center, Visibility = Visibility.Collapsed };

    // cartao do modelo
    private readonly TextBlock _modelTitle = new() { FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _folderText = new() { TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _stamp = new() { FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock _badgeText = new() { FontSize = 12.5, FontWeight = FontWeights.SemiBold };
    private readonly Border _badge = new() { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _openFolder = new() { Content = "Abrir pasta", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _copyFolder = new() { Content = "Copiar caminho", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _refresh = new() { Content = "Atualizar (F5)", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0), ToolTip = "Relê a pasta do modelo (somente leitura)" };
    private readonly ProgressBar _progress = new() { Height = 4, IsIndeterminate = true, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Button _cancelLoad = new() { Content = "Cancelar leitura", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };

    // comparacao
    private readonly ComboBox _compareBox = new() { MinWidth = 200, Height = 28 };
    private readonly CheckBox _onlyDiff = new() { Content = "Só as diferentes", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), IsEnabled = false };
    private readonly TextBlock _diffText = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly StackPanel _compareRow = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
    private readonly StackPanel _compareArea = new();

    // faixas
    private readonly Border _error = new() { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _errorText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _undoBar = new() { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _undoText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _undoBtn = new() { Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(12, 0, 0, 0) };
    private Action? _undoAction;

    private readonly Button _copyName = new() { Content = "Copiar nome", Height = 34, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 8) };
    private readonly Button _copyAll = new() { Content = "Copiar lista", Height = 34, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 8), ToolTip = "Copia as libs mostradas, uma por linha (Ctrl+Shift+C)" };
    private readonly Button _sort = new() { Content = "A → Z", Height = 32, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Inverter a ordem da lista" };
    private readonly Button _remove = new() { Content = "Remover lib…", Padding = new Thickness(16, 0, 16, 0), Height = 34, Margin = new Thickness(0, 0, 24, 8) };
    private readonly Button _copyMenu = new() { Content = "Copiar ▾", Padding = new Thickness(16, 0, 16, 0), Height = 34, Margin = new Thickness(0, 0, 8, 8), ToolTip = "Copiar o nome da lib selecionada ou a lista mostrada" };
    private readonly Button _more = new() { Content = "Mais ▾", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0), ToolTip = "Copiar o caminho da pasta e atualizar a leitura (F5)" };
    private readonly Button _compareToggle = new() { Content = "Comparar com outro modelo ▾", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 0, 8), HorizontalAlignment = HorizontalAlignment.Left, ToolTip = "Mostra as libs que um modelo tem e o outro não (só lê)" };
    private readonly TextBlock _filterHint = new() { Text = "Buscar lib (Ctrl+F)", IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), FontSize = 12.5 };

    private readonly Dictionary<string, int> _counts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Button> _chipByModel = new(StringComparer.OrdinalIgnoreCase);
    private List<string> _libs = new();
    private bool _loadFailed;
    private bool _countsLoading;
    private bool _ascending = true;
    private int _loadGen;
    private string? _other;
    private ModelosView.Diff? _diff;
    private List<string> _recent = new();

    public ModelosWindow(Window owner, AppSettings settings, IEnumerable<LogEntry> entries)
    {
        _settings = settings;
        _entries = entries;
        UiKit.StyleDialog(this, owner, "Modelos", 760);
        // redimensionavel (a lista cresce com a janela) e nunca maior que a tela
        ResizeMode = ResizeMode.CanResize;
        SizeToContent = SizeToContent.Manual;
        var work = SystemParameters.WorkArea;
        Height = Math.Min(s_h > 0 ? s_h : 700, work.Height - 40);
        MinHeight = Math.Min(480, Height);
        MinWidth = 540;
        if (s_w > 0) Width = Math.Min(s_w, work.Width - 20);
        if (!double.IsNaN(s_left))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Math.Clamp(s_left, work.Left, Math.Max(work.Left, work.Right - Width));
            Top = Math.Clamp(s_top, work.Top, Math.Max(work.Top, work.Bottom - Height));
        }
        Closing += (_, _) =>
        {
            if (WindowState != WindowState.Normal) return;
            s_w = Width; s_h = Height; s_left = Left; s_top = Top;
        };

        foreach (var t in settings.Rules.Select(r => r.TemplateJob).Where(t => t.Length > 0).Distinct())
            _templates.Items.Add(t);

        var header = UiKit.Header("Libs dos modelos", "Lidas do _FechamentoArquivos.bat de cada modelo.");
        header.ToolTip = "Incluir e remover atualiza a pasta e o job-modelo no Jenkins.";

        // ---- escolha do modelo: botoes (poucos modelos) ou lista suspensa (muitos)
        var modelRow = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        modelRow.Children.Add(Label("Modelo"));
        if (_templates.Items.Count > 0 && _templates.Items.Count <= MaxChipModels)
        {
            var wrap = new WrapPanel();
            foreach (var t in _templates.Items.Cast<string>())
            {
                var chip = new Button { Height = 28, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 4) };
                var model = t;
                chip.Click += (_, _) => _templates.SelectedItem = model;
                chip.PreviewKeyDown += (_, e) =>
                {
                    var step = e.Key is Key.Right or Key.Down ? 1 : e.Key is Key.Left or Key.Up ? -1 : 0;
                    if (step == 0) return;
                    e.Handled = true;
                    var i = Math.Clamp(_templates.SelectedIndex + step, 0, _templates.Items.Count - 1);
                    _templates.SelectedIndex = i;
                    if (_templates.SelectedItem is string s && _chipByModel.TryGetValue(s, out var c)) c.Focus();
                };
                _chipByModel[t] = chip;
                wrap.Children.Add(chip);
            }
            modelRow.Children.Add(wrap);
        }
        else modelRow.Children.Add(_templates);

        // ---- cartao do modelo escolhido: pasta, acesso, leitura e acoes
        _folderText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _stamp.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _badge.Child = _badgeText;
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(_modelTitle);
        titleRow.Children.Add(_badge);
        var info = new StackPanel();
        info.Children.Add(titleRow);
        info.Children.Add(_folderText);
        info.Children.Add(_stamp);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        actions.Children.Add(_openFolder);
        actions.Children.Add(_more);
        actions.Children.Add(_cancelLoad);
        var cardGrid = new Grid();
        cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cardGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MaxWidth = 340 });
        Grid.SetColumn(actions, 1);
        cardGrid.Children.Add(info);
        cardGrid.Children.Add(actions);
        var cardBody = new StackPanel();
        cardBody.Children.Add(cardGrid);
        cardBody.Children.Add(_progress);
        var modelCard = UiKit.Card(cardBody, new Thickness(0, 4, 0, 10));
        _openFolder.Click += (_, _) => OpenFolder();
        _copyFolder.Click += (_, _) => CopyFolderPath();
        _refresh.Click += (_, _) => _ = Safe(() => LoadLibsAsync());
        _cancelLoad.Click += (_, _) => CancelLoad();
        _more.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = _more, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            var copy = new MenuItem { Header = "Copiar caminho da pasta", IsEnabled = _copyFolder.IsEnabled };
            copy.Click += (_, _) => CopyFolderPath();
            var reload = new MenuItem { Header = "Atualizar leitura", InputGestureText = "F5", IsEnabled = _refresh.IsEnabled };
            reload.Click += (_, _) => _ = Safe(() => LoadLibsAsync());
            menu.Items.Add(copy);
            menu.Items.Add(reload);
            menu.IsOpen = true;
        };

        // ---- comparar com outro modelo (so lê)
        var cmpLabel = new TextBlock { Text = "Comparar com", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        cmpLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _diffText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _compareRow.Children.Add(cmpLabel);
        _compareRow.Children.Add(_compareBox);
        _compareRow.Children.Add(_onlyDiff);
        _compareRow.Children.Add(_diffText);
        _compareRow.Visibility = Visibility.Collapsed;
        _compareArea.Children.Add(_compareToggle);
        _compareArea.Children.Add(_compareRow);
        _compareArea.Visibility = _templates.Items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _compareToggle.Click += (_, _) =>
        {
            _compareRow.Visibility = _compareRow.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            UpdateCompareToggle();
        };
        _compareBox.SelectionChanged += (_, _) => { UpdateCompareToggle(); _ = Safe(async () => { await RefreshCompareAsync(); ApplyFilter(); }); };
        _onlyDiff.Checked += (_, _) => ApplyFilter();
        _onlyDiff.Unchecked += (_, _) => ApplyFilter();

        // ---- busca com contagem, ordem e recentes
        var searchRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = true };
        DockPanel.SetDock(_count, Dock.Right);
        _count.Margin = new Thickness(12, 0, 0, 0);
        _count.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        DockPanel.SetDock(_sort, Dock.Right);
        DockPanel.SetDock(_history, Dock.Right);
        DockPanel.SetDock(_clearFilter, Dock.Right);
        searchRow.Children.Add(_count);
        searchRow.Children.Add(_sort);
        searchRow.Children.Add(_history);
        searchRow.Children.Add(_clearFilter);
        var filterBox = new Grid();
        _filterHint.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        filterBox.Children.Add(_filter);
        filterBox.Children.Add(_filterHint);
        searchRow.Children.Add(filterBox);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_count, System.Windows.Automation.AutomationLiveSetting.Polite);
        _sort.Click += (_, _) =>
        {
            _ascending = !_ascending;
            _sort.Content = _ascending ? "A → Z" : "Z → A";
            ApplyFilter();
        };
        _clearFilter.Click += (_, _) => { _filter.Clear(); _filter.Focus(); };
        _history.Click += (_, _) => ShowRecent();

        // ---- faixas de erro e de desfazer
        _error.SetResourceReference(Border.BackgroundProperty, "DangerSoftBrush");
        _errorText.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        var retry = new Button { Content = "Tentar de novo", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(12, 0, 0, 0) };
        retry.Click += (_, _) => _ = Safe(() => LoadLibsAsync());
        var copyErr = new Button { Content = "Copiar caminho", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(12, 0, 0, 0) };
        copyErr.Click += (_, _) => CopyFolderPath();
        var errButtons = new StackPanel { Orientation = Orientation.Horizontal };
        errButtons.Children.Add(copyErr);
        errButtons.Children.Add(retry);
        DockPanel.SetDock(errButtons, Dock.Right);
        var errRow = new DockPanel { LastChildFill = true };
        errRow.Children.Add(errButtons);
        errRow.Children.Add(_errorText);
        _error.Child = errRow;
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_error, System.Windows.Automation.AutomationLiveSetting.Polite);

        _undoBar.SetResourceReference(Border.BackgroundProperty, "SuccessSoftBrush");
        _undoText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
        var undoClose = new Button { Content = "✕", Width = 28, Height = 28, MinHeight = 0, Padding = new Thickness(0), Margin = new Thickness(8, 0, 0, 0), ToolTip = "Fechar o aviso" };
        undoClose.Click += (_, _) => _undoBar.Visibility = Visibility.Collapsed;
        _undoBtn.Click += (_, _) => { _undoBar.Visibility = Visibility.Collapsed; _undoAction?.Invoke(); };
        var undoRight = new StackPanel { Orientation = Orientation.Horizontal };
        undoRight.Children.Add(_undoBtn);
        undoRight.Children.Add(undoClose);
        DockPanel.SetDock(undoRight, Dock.Right);
        var undoRow = new DockPanel { LastChildFill = true };
        undoRow.Children.Add(undoRight);
        undoRow.Children.Add(_undoText);
        _undoBar.Child = undoRow;
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_undoBar, System.Windows.Automation.AutomationLiveSetting.Polite);

        // ---- lista
        _list.SetResourceReference(Control.BackgroundProperty, "SurfaceBrush");
        _list.MouseDoubleClick += (_, e) => { if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(_list, d) is ListBoxItem) CopyNames(); };
        _list.SelectionChanged += (_, _) => UpdateButtons();
        _list.PreviewKeyDown += (_, e) =>
        {
            if (_list.SelectedItem is null) return;
            if (e.Key is Key.Delete or Key.Enter) { OpenRemoveDialog(); e.Handled = true; }
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) { CopyNames(); e.Handled = true; }
        };
        _list.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(_list, d) is ListBoxItem item)
            {
                if (!item.IsSelected) { _list.SelectedItems.Clear(); item.IsSelected = true; }
            }
            else e.Handled = true;
        };
        _list.ContextMenuOpening += (_, e) => { if (!BuildListMenu()) e.Handled = true; };
        _empty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var listArea = new Grid();
        listArea.Children.Add(_list);
        listArea.Children.Add(_empty);

        // ---- botoes (quebram em duas linhas se a janela ficar estreita)
        var add = new Button { Content = "Incluir lib…", Padding = new Thickness(16, 0, 16, 0), Height = 34, Margin = new Thickness(0, 0, 8, 8), ToolTip = "Incluir uma lib nos modelos (Ctrl+N)" };
        add.SetResourceReference(StyleProperty, "PrimaryButton");
        add.Click += (_, _) => OpenAddDialog();
        _remove.Click += (_, _) => OpenRemoveDialog();
        _copyName.Click += (_, _) => CopyNames();
        _copyAll.Click += (_, _) => CopyAll();
        _copyMenu.Click += (_, _) =>
        {
            var menu = new ContextMenu { PlacementTarget = _copyMenu, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
            var one = new MenuItem { Header = _copyName.Content?.ToString() ?? "Copiar nome", IsEnabled = _copyName.IsEnabled, InputGestureText = "Ctrl+C" };
            one.Click += (_, _) => CopyNames();
            var all = new MenuItem { Header = "Copiar lista mostrada", IsEnabled = _copyAll.IsEnabled, InputGestureText = "Ctrl+Shift+C" };
            all.Click += (_, _) => CopyAll();
            menu.Items.Add(one);
            menu.Items.Add(all);
            menu.IsOpen = true;
        };
        var close = new Button { Content = "Fechar", Width = 90, Height = 34, IsCancel = true, Margin = new Thickness(0, 0, 0, 8) };
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(_copyMenu);
        buttons.Children.Add(_remove);
        buttons.Children.Add(add);
        buttons.Children.Add(close);

        var root = new Grid { Margin = new Thickness(20, 20, 20, 12) };
        for (var i = 0; i < 10; i++)
            root.RowDefinitions.Add(new RowDefinition { Height = i == 7 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        void Put(UIElement e, int row) { Grid.SetRow(e, row); root.Children.Add(e); }
        Put(header, 0);
        Put(modelRow, 1);
        Put(modelCard, 2);
        Put(_compareArea, 3);
        Put(searchRow, 4);
        Put(_undoBar, 5);
        Put(_error, 6);
        Put(listArea, 7);
        Put(_status, 8);
        Put(buttons, 9);
        Content = root;

        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_status, System.Windows.Automation.AutomationLiveSetting.Polite);
        foreach (var (el, name) in new (DependencyObject, string)[]
        {
            (_templates, "Modelo"), (_filter, "Buscar lib"), (_list, "Libs do modelo"), (_openFolder, "Abrir a pasta do modelo"),
            (_copyFolder, "Copiar o caminho da pasta do modelo"), (_refresh, "Atualizar a leitura do modelo"), (_cancelLoad, "Cancelar a leitura"),
            (_copyName, "Copiar nome da lib"), (_copyAll, "Copiar a lista de libs mostradas"), (_remove, "Remover lib selecionada"),
            (add, "Incluir lib nos modelos"), (close, "Fechar"), (retry, "Tentar ler a pasta de novo"), (copyErr, "Copiar o caminho da pasta"),
            (_compareBox, "Comparar com outro modelo"), (_onlyDiff, "Mostrar só as libs diferentes"), (_sort, "Inverter a ordem"),
            (_history, "Buscas recentes"), (_clearFilter, "Limpar a busca"), (_progress, "Lendo a pasta do modelo"),
        })
            System.Windows.Automation.AutomationProperties.SetName(el, name);

        _templates.SelectionChanged += (_, _) =>
        {
            _undoBar.Visibility = Visibility.Collapsed;
            UpdateChips();
            RebuildCompareItems();
            _ = Safe(() => LoadLibsAsync());
        };
        _filter.TextChanged += (_, _) => { _filterHint.Visibility = _filter.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible; _clearFilter.Visibility = _filter.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; ApplyFilter(); };
        _filter.LostFocus += (_, _) =>
        {
            if (_filter.Text.Trim().Length == 0) return;
            _recent = ModelosView.PushRecent(_recent, _filter.Text);
            _history.IsEnabled = true;
        };
        _filter.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _filter.Text.Length > 0) { _filter.Clear(); e.Handled = true; }
            else if (e.Key == Key.Down && _list.Items.Count > 0)
            {
                if (_list.SelectedIndex < 0) _list.SelectedIndex = 0;
                _list.Focus();
                e.Handled = true;
            }
        };
        PreviewKeyDown += OnKey;
        if (_templates.Items.Count > 0) _templates.SelectedIndex = 0;
        else ShowEmptyModels();
        UpdateButtons();
        Loaded += (_, _) => { _filter.Focus(); _ = Safe(LoadCountsAsync); };
    }

    // ------------------------------------------------------------ pecas de interface

    private static TextBlock Label(string text)
    {
        var l = new TextBlock { Text = text, FontSize = 12.5, Margin = new Thickness(0, 10, 0, 4) };
        l.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        return l;
    }

    private void UpdateCompareToggle()
    {
        var open = _compareRow.Visibility == Visibility.Visible;
        var other = _compareBox.SelectedIndex > 0 ? _compareBox.SelectedItem as string : null;
        _compareToggle.Content = (other is not null ? "✓ Comparando com " + other : "Comparar com outro modelo") + (open ? " ▴" : " ▾");
    }

    private string? Selected => _templates.SelectedItem as string;

    private void ShowEmptyModels()
    {
        _empty.Text = "Nenhum modelo configurado.\nInforme o job-modelo nas regras de versão, na aba Configurações.";
        _empty.Visibility = Visibility.Visible;
        _filter.IsEnabled = false;
        _openFolder.IsEnabled = _copyFolder.IsEnabled = _refresh.IsEnabled = _more.IsEnabled = false;
        _modelTitle.Text = "—";
        SetBadge("", "TextMutedBrush", "NeutralSoftBrush");
    }

    private void SetBadge(string text, string fg, string bg)
    {
        _badgeText.Text = text;
        _badgeText.SetResourceReference(TextBlock.ForegroundProperty, fg);
        _badge.SetResourceReference(Border.BackgroundProperty, bg);
        _badge.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Botoes de modelo: o escolhido em destaque, com a contagem de libs quando ja foi lida.</summary>
    private void UpdateChips()
    {
        foreach (var (model, chip) in _chipByModel)
        {
            var plain = ModelosView.CountLabel(model, _counts.TryGetValue(model, out var n) ? n : null, _countsLoading);
            var on = string.Equals(model, Selected, StringComparison.OrdinalIgnoreCase);
            chip.Content = on ? "✓ " + plain : plain;
            chip.ClearValue(StyleProperty);
            if (on)
            {
                chip.SetResourceReference(Control.BackgroundProperty, "PrimarySoftBrush");
                chip.SetResourceReference(Control.BorderBrushProperty, "PrimaryBrush");
            }
            else
            {
                chip.ClearValue(Control.BackgroundProperty);
                chip.ClearValue(Control.BorderBrushProperty);
            }
            System.Windows.Automation.AutomationProperties.SetName(chip, "Modelo " + plain + (on ? " (escolhido)" : ""));
        }
    }

    private void RebuildCompareItems()
    {
        var keep = _other;
        _compareBox.Items.Clear();
        _compareBox.Items.Add("Sem comparação");
        foreach (var t in _templates.Items.Cast<string>().Where(t => !string.Equals(t, Selected, StringComparison.OrdinalIgnoreCase))) _compareBox.Items.Add(t);
        var idx = keep is null ? 0 : _compareBox.Items.IndexOf(keep);
        _compareBox.SelectedIndex = Math.Max(0, idx);
    }

    /// <summary>Roda uma tarefa solta sem deixar excecao inesperada derrubar o app.</summary>
    private async Task Safe(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex)
        {
            AppLog.Warn("Janela Modelos: falha inesperada.", ex);
            _status.Text = "Algo deu errado: " + ex.Message;
        }
    }

    // ------------------------------------------------------------ leitura (somente leitura, fora da tela)

    private async Task LoadCountsAsync()
    {
        _countsLoading = true;
        UpdateChips();
        try
        {
            foreach (var t in _templates.Items.Cast<string>().ToList())
            {
                try { _counts[t] = await Task.Run(() => TemplateLibService.ListLibs(_settings, t).Count); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                UpdateChips();
            }
        }
        finally { _countsLoading = false; UpdateChips(); }
    }

    private (List<string> Libs, DateTime? Changed) ReadModel(string model)
    {
        var libs = TemplateLibService.ListLibs(_settings, model);
        DateTime? changed = null;
        try { if (TemplateLibService.FindBatFile(_settings, model) is { } bat) changed = File.GetLastWriteTime(bat); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return (libs, changed);
    }

    private async Task LoadLibsAsync()
    {
        var gen = ++_loadGen;
        _libs = new List<string>();
        _loadFailed = false;
        _error.Visibility = Visibility.Collapsed;
        var model = Selected;
        if (model is null) { ApplyFilter(); return; }

        var folder = TemplateLibService.TemplateFolder(_settings, model);
        _modelTitle.Text = model;
        _folderText.Text = folder;
        _folderText.ToolTip = folder;
        _stamp.Text = "";
        _progress.Visibility = Visibility.Visible;
        _cancelLoad.Visibility = Visibility.Visible;
        SetBadge("Lendo…", "TextMutedBrush", "NeutralSoftBrush");
        var sw = Stopwatch.StartNew();
        try
        {
            var (libs, changed) = await Task.Run(() => ReadModel(model));
            if (gen != _loadGen) return;   // cancelado ou trocou de modelo
            _libs = libs.OrderBy(l => l, StringComparer.OrdinalIgnoreCase).ToList();
            _counts[model] = _libs.Count;
            SetBadge($"✓ Acessível · {Math.Max(1, (int)sw.ElapsedMilliseconds)} ms", "SuccessBrush", "SuccessSoftBrush");
            _stamp.Text = ModelosView.ReadStamp(DateTime.Now, changed);
            _status.Text = $"{_libs.Count:N0} libs registradas neste modelo.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (gen != _loadGen) return;
            _loadFailed = true;
            _errorText.Text = $"Não foi possível ler a pasta do modelo ({folder}). {ModelosView.ErrorCause(ex)}";
            _error.Visibility = Visibility.Visible;
            _status.Text = "";
            SetBadge("✗ Sem acesso", "DangerBrush", "DangerSoftBrush");
            _stamp.Text = $"tentativa às {DateTime.Now:HH:mm}";
        }
        finally
        {
            if (gen == _loadGen) { _progress.Visibility = Visibility.Collapsed; _cancelLoad.Visibility = Visibility.Collapsed; }
        }
        UpdateChips();
        await RefreshCompareAsync();
        ApplyFilter();
    }

    private void CancelLoad()
    {
        _loadGen++;   // a leitura em curso termina sozinha e o resultado e descartado
        _progress.Visibility = Visibility.Collapsed;
        _cancelLoad.Visibility = Visibility.Collapsed;
        SetBadge("Leitura cancelada", "WarningBrush", "WarningSoftBrush");
        _status.Text = "Leitura cancelada. Use Atualizar (F5) para tentar de novo.";
    }

    private async Task RefreshCompareAsync()
    {
        var other = _compareBox.SelectedIndex > 0 ? _compareBox.SelectedItem as string : null;
        _other = other;
        _diff = null;
        _onlyDiff.IsEnabled = other is not null;
        if (other is null) { _diffText.Text = ""; return; }
        _diffText.Text = $"Lendo {other}…";
        try
        {
            var otherLibs = await Task.Run(() => TemplateLibService.ListLibs(_settings, other));
            if (_other != other) return;
            _diff = ModelosView.Compare(_libs, otherLibs);
            _diffText.Text = ModelosView.DiffText(_diff, other);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (_other == other) _diffText.Text = $"Não foi possível ler {other}: {ModelosView.ErrorCause(ex)}";
        }
    }

    // ------------------------------------------------------------ lista

    private void ApplyFilter()
    {
        var text = _filter.Text.Trim();
        var rows = new List<(string Lib, bool Ghost)>();
        var mine = _libs.AsEnumerable();
        if (_diff is not null && _onlyDiff.IsChecked == true) mine = mine.Where(l => _diff.OnlyMine.Contains(l, StringComparer.OrdinalIgnoreCase));
        rows.AddRange(mine.Where(l => ModelosView.Matches(l, text)).Select(l => (l, false)));
        if (_diff is not null) rows.AddRange(_diff.OnlyOther.Where(l => ModelosView.Matches(l, text)).Select(l => (l, true)));
        rows = rows.OrderBy(r => r.Lib, _ascending ? StringComparer.OrdinalIgnoreCase : Comparer<string>.Create((a, b) => StringComparer.OrdinalIgnoreCase.Compare(b, a))).ToList();

        var selectedBefore = _list.SelectedItems.Cast<TextBlock>().Select(t => ((RowTag)t.Tag).Lib).ToHashSet(StringComparer.OrdinalIgnoreCase);
        _list.Items.Clear();
        foreach (var (lib, ghost) in rows)
        {
            var note = _diff is null ? null : ghost ? "só em " + _other : _diff.OnlyMine.Contains(lib, StringComparer.OrdinalIgnoreCase) ? "só neste" : null;
            var row = Row(lib, text, note, ghost);
            _list.Items.Add(row);
            if (selectedBefore.Contains(lib)) _list.SelectedItems.Add(row);
        }

        var total = _libs.Count + (_diff?.OnlyOther.Count ?? 0);
        _count.Text = text.Length == 0 && rows.Count == total ? $"{total:N0} libs" : $"{rows.Count:N0} de {total:N0} libs";
        if (Selected is null) return;
        if (_loadFailed) _empty.Visibility = Visibility.Collapsed;
        else if (rows.Count == 0)
        {
            _empty.Text = _libs.Count == 0 && _diff is null ? "Este modelo ainda não tem libs registradas.\nUse “Incluir lib…” para registrar a primeira."
                : _onlyDiff.IsChecked == true && text.Length == 0 ? "Os dois modelos têm exatamente as mesmas libs."
                : "Nenhuma lib com esse texto.\nApague a busca para ver todas.";
            _empty.Visibility = Visibility.Visible;
        }
        else _empty.Visibility = Visibility.Collapsed;
        UpdateButtons();
    }

    /// <summary>Linha da lista: nome em fonte monoespacada, com o trecho buscado em destaque e, na comparacao, a marca "só neste / só em X".</summary>
    private static TextBlock Row(string lib, string query, string? note, bool ghost)
    {
        var t = new TextBlock { FontFamily = new FontFamily("Consolas"), FontSize = 13, Margin = new Thickness(6, 5, 6, 5), Tag = new RowTag(lib, ghost) };
        if (ghost) t.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var at = words.Length == 0 ? -1 : lib.IndexOf(words[0], StringComparison.OrdinalIgnoreCase);
        if (at < 0) t.Inlines.Add(new System.Windows.Documents.Run(lib));
        else
        {
            t.Inlines.Add(new System.Windows.Documents.Run(lib[..at]));
            var hit = new System.Windows.Documents.Run(lib.Substring(at, words[0].Length)) { FontWeight = FontWeights.Bold };
            hit.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "PrimaryBrush");
            t.Inlines.Add(hit);
            t.Inlines.Add(new System.Windows.Documents.Run(lib[(at + words[0].Length)..]));
        }
        if (note is not null)
        {
            var n = new System.Windows.Documents.Run("   ·  " + note) { FontFamily = new FontFamily("Segoe UI"), FontSize = 12.5, FontWeight = FontWeights.SemiBold };
            n.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, ghost ? "WarningBrush" : "PrimaryBrush");
            t.Inlines.Add(n);
        }
        return t;
    }

    private List<RowTag> SelectedTags => _list.SelectedItems.Cast<TextBlock>().Select(t => (RowTag)t.Tag).ToList();

    /// <summary>A lib selecionada, quando e exatamente uma e esta de fato neste modelo.</summary>
    private string? SelectedLib => SelectedTags is [{ Ghost: false } only] ? only.Lib : null;

    private void UpdateButtons()
    {
        var tags = SelectedTags;
        var one = SelectedLib is not null;
        _copyName.IsEnabled = tags.Count > 0;
        _copyName.Content = tags.Count > 1 ? "Copiar nomes" : "Copiar nome";
        _remove.IsEnabled = one;
        _copyAll.IsEnabled = _list.Items.Count > 0;
        _copyMenu.IsEnabled = _copyName.IsEnabled || _copyAll.IsEnabled;
        _remove.ToolTip = one ? "Tira a lib selecionada dos modelos escolhidos (Delete)"
            : tags.Count > 1 ? "Selecione uma lib só para remover" : tags.Count == 1 ? "Essa lib não está neste modelo: use Incluir lib…" : "Selecione uma lib na lista";
        _copyName.ToolTip = tags.Count > 0 ? "Copia o nome (ou os nomes, um por linha) da seleção (duplo clique ou Ctrl+C)" : "Selecione uma lib na lista";
        var sel = ModelosView.SelectionText(tags.Count, _list.Items.Count);
        if (_list.Items.Count > 0 || _libs.Count > 0)
        {
            var baseText = _count.Text.Split(" · ")[0];
            _count.Text = sel.Length == 0 ? baseText : baseText + " · " + sel;
        }
    }

    private bool BuildListMenu()
    {
        var tags = SelectedTags;
        if (tags.Count == 0) return false;
        var menu = new ContextMenu();
        MenuItem Item(string header, Action act, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            mi.Click += (_, _) => act();
            return mi;
        }
        menu.Items.Add(Item(tags.Count > 1 ? "Copiar nomes" : "Copiar nome", CopyNames));
        if (tags is [{ Ghost: true } ghost])
            menu.Items.Add(Item("Incluir neste modelo…", () => OpenAddDialog(ghost.Lib)));
        else
        {
            menu.Items.Add(Item("Remover lib…", () => OpenRemoveDialog(), tags.Count == 1));
            menu.Items.Add(Item("Em quais modelos existe?", () => { var l = SelectedLib; if (l is not null) _ = Safe(() => ShowWhereAsync(l)); }, tags.Count == 1));
        }
        _list.ContextMenu = menu;
        return true;
    }

    private void ShowRecent()
    {
        var menu = new ContextMenu { PlacementTarget = _history, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var term in _recent)
        {
            var t = term;
            var mi = new MenuItem { Header = t };
            mi.Click += (_, _) => { _filter.Text = t; _filter.Focus(); _filter.CaretIndex = t.Length; };
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    // ------------------------------------------------------------ acoes

    private void SetStatus(string text) => _status.Text = text;

    private static bool TryCopy(string text)
    {
        try { Clipboard.SetText(text); return true; }
        catch (System.Runtime.InteropServices.COMException) { return false; }
    }

    private void CopyNames()
    {
        var names = SelectedTags.Select(t => t.Lib).ToList();
        if (names.Count == 0) return;
        SetStatus(!TryCopy(ModelosView.JoinLines(names)) ? "Não foi possível acessar a área de transferência."
            : names.Count == 1 ? $"Nome copiado: {names[0]}" : $"{names.Count} nomes copiados (um por linha).");
    }

    private void CopyAll()
    {
        var names = _list.Items.Cast<TextBlock>().Select(t => ((RowTag)t.Tag).Lib).ToList();
        if (names.Count == 0) return;
        SetStatus(!TryCopy(ModelosView.JoinLines(names)) ? "Não foi possível acessar a área de transferência." : $"{names.Count:N0} libs copiadas (uma por linha).");
    }

    private void CopyFolderPath()
    {
        if (Selected is null) return;
        var folder = TemplateLibService.TemplateFolder(_settings, Selected);
        SetStatus(TryCopy(folder) ? "Caminho copiado: " + folder : "Não foi possível acessar a área de transferência.");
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

    private async Task ShowWhereAsync(string lib)
    {
        _status.Text = "Conferindo os modelos…";
        var byModel = new Dictionary<string, IReadOnlyList<string>?>();
        foreach (var m in _templates.Items.Cast<string>())
        {
            if (string.Equals(m, Selected, StringComparison.OrdinalIgnoreCase)) { byModel[m] = _libs; continue; }
            try { byModel[m] = await Task.Run(() => TemplateLibService.ListLibs(_settings, m)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { byModel[m] = null; }
        }
        _status.Text = "";
        MessageDialog.Info(this, "Onde a lib existe", lib + Environment.NewLine + Environment.NewLine + ModelosView.WhereText(lib, byModel));
    }

    private void ShowUndo(string text, string button, Action action)
    {
        _undoText.Text = text;
        _undoBtn.Content = button;
        _undoAction = action;
        System.Windows.Automation.AutomationProperties.SetName(_undoBtn, button);
        _undoBar.Visibility = Visibility.Visible;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (ctrl && !shift && e.Key == Key.F) { _filter.Focus(); _filter.SelectAll(); e.Handled = true; }
        else if (ctrl && !shift && e.Key == Key.N) { OpenAddDialog(); e.Handled = true; }
        else if (e.Key == Key.F5) { _ = Safe(() => LoadLibsAsync()); e.Handled = true; }
        else if (ctrl && shift && e.Key == Key.C) { CopyAll(); e.Handled = true; }
    }

    /// <summary>Texto da area de transferencia, se parecer o nome de uma lib que ainda nao esta no modelo.</summary>
    private string? ClipboardLibName()
    {
        try
        {
            if (!Clipboard.ContainsText()) return null;
            var t = Clipboard.GetText().Trim();
            return ModelosView.LooksLikeLibName(t) && !_libs.Contains(t, StringComparer.OrdinalIgnoreCase) ? t : null;
        }
        catch (System.Runtime.InteropServices.COMException) { return null; }
    }

    private void OpenRemoveDialog(string? lib = null)
    {
        lib ??= SelectedLib;
        if (lib is null)
        {
            _status.Text = "Selecione, na lista, uma lib (só uma) que deseja remover.";
            return;
        }
        var before = _libs.ToList();
        var dialog = new RemoverLibWindow(this, _settings, lib, _templates.Items.Cast<string>().ToList(), Selected, _entries);
        if (dialog.ShowDialog() == true || dialog.Applied) _ = Safe(() => AfterChangeAsync(before));
    }

    private void OpenAddDialog(string? initialName = null)
    {
        var before = _libs.ToList();
        var dialog = new IncluirLibWindow(this, _settings, _templates.Items.Cast<string>().ToList(), Selected, _entries)
        {
            InitialName = initialName ?? ClipboardLibName()
        };
        if (dialog.ShowDialog() == true || dialog.Applied) _ = Safe(() => AfterChangeAsync(before));
    }

    /// <summary>Releitura depois de incluir/remover: rola ate a lib alterada e oferece reabrir a janela oposta ("Desfazer" nao grava nada sozinho).</summary>
    private async Task AfterChangeAsync(List<string> before)
    {
        await LoadLibsAsync();
        var (added, removed) = ModelosView.Changed(before, _libs);
        if (added is not null)
        {
            _filter.Clear();
            SelectLib(added);
            ShowUndo($"✓ Lib {added} incluída neste modelo.", "Desfazer (abrir Remover…)", () => OpenRemoveDialog(added));
        }
        else if (removed is not null)
            ShowUndo($"✓ Lib {removed} removida deste modelo.", "Desfazer (abrir Incluir…)", () => OpenAddDialog(removed));
        else _status.Text = "Concluído. A lista deste modelo não mudou (a lib pode ter ido só para outros modelos).";
    }

    private void SelectLib(string lib)
    {
        foreach (var item in _list.Items.Cast<TextBlock>())
        {
            if (!string.Equals(((RowTag)item.Tag).Lib, lib, StringComparison.OrdinalIgnoreCase)) continue;
            _list.SelectedItems.Clear();
            _list.SelectedItem = item;
            _list.ScrollIntoView(item);
            return;
        }
    }
}
