using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using DdlCore = global::DdlMonitor;
using MonitorSVN.Models;
using MonitorSVN.Services;
using static MonitorSVN.UiKit;

namespace MonitorSVN;

/// <summary>
/// Conferência de DDL: explica, só lendo, o que o monitor faz com um requisito; gera o .sql dos pendentes; acompanha o que já foi
/// aplicado e o que falta; e permite ignorar um requisito (ou só uma pasta de versão) quando o aviso é falso.
/// Ignorar só mexe no estado do monitor, nunca nos bancos, e tem Desfazer.
/// </summary>
public sealed class DdlWindow : Window
{
    private const string AllFolders = "Todas as pastas";

    private enum Kind { Info, Success, Warning, Error }

    private sealed record TrackRow(int Req, string Version, string Database, IReadOnlyList<string> ObjectList, string Author, string DateText, string Folder)
    {
        public string Objects => string.Join(", ", ObjectList);
        /// <summary>Os dois primeiros objetos e "+N" com o resto; o texto inteiro vai no tooltip e no detalhe.</summary>
        public string ObjectsShort => ObjectList.Count <= 2 ? Objects : string.Join(", ", ObjectList.Take(2)) + $" +{ObjectList.Count - 2}";
        public bool Matches(string q) => q.Length == 0 ||
            Req.ToString().Contains(q, StringComparison.OrdinalIgnoreCase) || Version.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            Database.Contains(q, StringComparison.OrdinalIgnoreCase) || Author.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            Objects.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private readonly AppSettings _settings;
    private readonly string _dataFolder;
    private readonly TextBox _req = new() { Width = 130, Height = 32, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Número do requisito (Req.)" };
    private readonly Button _explain = new() { Content = "Explicar", Width = 100, Height = 32, ToolTip = "Mostra o que o monitor faz com o requisito (Enter ou Ctrl+Enter)" };
    private readonly MenuItem _generate = new() { Header = "Gerar script deste requisito",
        ToolTip = "Gera o arquivo .sql dos comandos pendentes do requisito (por banco). Só lê; não executa nada." };
    private readonly MenuItem _generateAll = new() { Header = "Gerar todos pendentes",
        ToolTip = "Gera de uma vez o script de todos os requisitos ainda não aplicados (um .sql por banco, na ordem do commit). Só lê; não executa nada." };
    private readonly Button _genBtn = new() { Content = "Gerar ▾", Width = 100, Height = 32, Margin = new Thickness(8, 0, 0, 0),
        ToolTip = "Gera o arquivo .sql do requisito ou de todos os pendentes. Só lê; não executa nada." };
    private readonly Button _histBtn = new() { Content = "▾", Width = 30, Height = 32, MinHeight = 0, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0),
        ToolTip = "Últimos requisitos consultados" };
    private readonly List<int> _history = new();
    private readonly Button _ignore = new() { Content = "Ignorar este requisito…", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), FontSize = 12, Margin = new Thickness(8, 0, 0, 0),
        ToolTip = "Para de conferir e avisar este requisito (ou só uma pasta de versão). Dá para desfazer." };
    private readonly Button _refresh = new() { Content = "Atualizar", Height = 34, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0), ToolTip = "Relê os acompanhamentos (F5)" };
    private readonly TextBlock _updated = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly TextBlock _cardPendingCount = new(), _cardAppliedCount = new(), _cardIgnoredCount = new();
    private readonly TextBox _pendingSearch = NewSearch("Buscar por req, versão, banco, autor ou objeto (Ctrl+F)");
    private readonly TextBox _appliedSearch = NewSearch("Buscar por req, versão, banco, autor ou objeto (Ctrl+F)");
    private readonly TextBlock _pendingCount = new(), _appliedCount = new();
    private readonly TextBlock _pendingEmpty = NewEmpty(), _appliedEmpty = NewEmpty(), _ignoredEmpty = NewEmpty();
    private readonly TextBlock _pendingDetailTitle = NewDetailTitle(), _appliedDetailTitle = NewDetailTitle();
    private readonly TextBox _pendingDetail = NewDetailBox(), _appliedDetail = NewDetailBox();
    private readonly Button _appExplain = new() { Content = "Explicar", Height = 30, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), IsEnabled = false };
    private List<TrackRow> _pendingRows = new(), _appliedRows = new();

    private static TextBox NewSearch(string tip) => new() { Height = 30, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = tip };
    private static TextBlock NewEmpty() => new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center, MaxWidth = 440, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private static TextBlock NewDetailTitle() => new() { FontWeight = FontWeights.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private static TextBox NewDetailBox() => new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        Height = double.NaN, VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(8, 6, 8, 6)
    };
    private readonly Button _cancel = new() { Content = "Cancelar", Width = 90, Height = 28, Visibility = Visibility.Collapsed, Margin = new Thickness(12, 0, 0, 0) };
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, Height = 4, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8) };

    private readonly Border _banner = new() { Visibility = Visibility.Collapsed, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _bannerText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _bannerAction = new() { Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(12, 0, 0, 0), Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer _bannerTimer = new();
    private Action? _bannerCallback;

    private readonly TabControl _tabs = new();
    private readonly TabItem _resultTab = new() { Header = "Resultado" };
    private readonly TabItem _pendingTab = new() { Header = "Não aplicados" };
    private readonly TabItem _appliedTab = new() { Header = "Aplicados" };
    private readonly TabItem _ignoredTab = new() { Header = "Ignorados" };

    private readonly StackPanel _summary = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 10) };
    private readonly TextBox _output = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, FontFamily = new System.Windows.Media.FontFamily("Consolas"),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        Height = double.NaN, VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top
    };
    private readonly Button _copy = new() { Content = "Copiar resultado", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), FontSize = 12,
                                            ToolTip = "Copia a análise para mandar ao suporte" };
    private readonly Button _openFolder = new() { Content = "Abrir pasta do último script", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), FontSize = 12,
                                                  Margin = new Thickness(8, 0, 0, 0), IsEnabled = false, ToolTip = "Abre a pasta do último .sql gerado" };

    private readonly DataGrid _pendingGrid = ResumoWindow.NewGrid(double.PositiveInfinity);
    private readonly DataGrid _appliedGrid = ResumoWindow.NewGrid(double.PositiveInfinity);
    private readonly Button _rowExplain = new() { Content = "Explicar", Height = 30, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), IsEnabled = false };
    private readonly Button _rowGenerate = new() { Content = "Gerar script deste req", Height = 30, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };
    private readonly Button _rowIgnore = new() { Content = "Ignorar…", Height = 30, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };

    private readonly ListBox _ignored = new();
    private readonly Button _remove = new() { Content = "Voltar a conferir", Height = 32, Padding = new Thickness(14, 0, 14, 0), IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };

    private List<DdlCore.State.IgnoreRule> _rules = [];
    private string? _lastFolder;
    private CancellationTokenSource? _cts;
    private bool _busy;

    public DdlWindow(Window owner, AppSettings settings, string dataFolder)
    {
        _settings = settings;
        _dataFolder = dataFolder;
        UiKit.StyleTool(this, "Conferência de DDL", 1020, 800, 760, 520);

        _explain.SetResourceReference(StyleProperty, "PrimaryButton");
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

        // ---- formulario: requisito (com historico) + acao principal + Gerar
        var form = new WrapPanel { Orientation = Orientation.Horizontal };
        var reqLabel = FieldLabel("Requisito");
        var reqRow = new StackPanel { Orientation = Orientation.Horizontal };
        reqRow.Children.Add(_req);
        reqRow.Children.Add(_histBtn);
        var reqHint = new TextBlock { Text = "Enter ou Ctrl+Enter explica", FontSize = 11.5, Margin = new Thickness(0, 4, 0, 0) };
        reqHint.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var reqBox = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        reqBox.Children.Add(reqLabel);
        reqBox.Children.Add(reqRow);
        reqBox.Children.Add(reqHint);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 20, 0, 0) };
        actions.Children.Add(_explain);
        actions.Children.Add(_genBtn);
        actions.Children.Add(_cancel);
        var genMenu = new ContextMenu();
        genMenu.Items.Add(_generate);
        genMenu.Items.Add(_generateAll);
        _genBtn.Click += (_, _) => { genMenu.PlacementTarget = _genBtn; genMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; genMenu.IsOpen = true; };
        _histBtn.Click += (_, _) => ShowHistory();
        form.Children.Add(reqBox);
        form.Children.Add(actions);
        var header = Header("Conferência de DDL", "Veja por que um requisito foi (ou não foi) avisado, gere o script e acompanhe o que falta aplicar. Somente leitura: nenhum banco é alterado.");

        // ---- aviso (banner)
        var bannerRow = new DockPanel();
        DockPanel.SetDock(_bannerAction, Dock.Right);
        bannerRow.Children.Add(_bannerAction);
        bannerRow.Children.Add(_bannerText);
        _banner.Child = bannerRow;
        AutomationProperties.SetLiveSetting(_banner, AutomationLiveSetting.Polite);

        // ---- aba Resultado
        var resultGrid = new Grid();
        resultGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        resultGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        resultGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Place(resultGrid, _summary, 0, 0);
        Place(resultGrid, _output, 0, 1);
        var resultButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
        resultButtons.Children.Add(_copy);
        resultButtons.Children.Add(_openFolder);
        resultButtons.Children.Add(_ignore);
        Place(resultGrid, resultButtons, 0, 2);
        _resultTab.Content = Pad(resultGrid);

        // ---- abas Nao aplicados / Aplicados: busca, tabela com etiquetas, detalhe e estado vazio
        foreach (var (g, last, lastPath) in new[] { (_pendingGrid, "Objetos pendentes", nameof(TrackRow.ObjectsShort)), (_appliedGrid, "Objetos aplicados", nameof(TrackRow.ObjectsShort)) })
        {
            ResumoWindow.AddColumn(g, "Req", nameof(TrackRow.Req), 80);
            g.Columns.Add(PillColumn("Versão", nameof(TrackRow.Version), 190, "PrimarySoftBrush", "PrimaryBrush"));
            g.Columns.Add(PillColumn("Banco modelo", nameof(TrackRow.Database), 230, "NeutralSoftBrush", "TextBrush"));
            g.Columns.Add(new DataGridTextColumn { Header = last, Binding = new Binding(lastPath), Width = 260, ElementStyle = ObjectsStyle() });
            ResumoWindow.AddColumn(g, "Autor", nameof(TrackRow.Author), 130);
            g.Columns.Add(new DataGridTextColumn { Header = g == _pendingGrid ? "Commit" : "Aplicado em", Binding = new Binding(nameof(TrackRow.DateText)), Width = 120 });
        }
        AutomationProperties.SetName(_pendingGrid, "Requisitos com script ainda não aplicado");
        AutomationProperties.SetName(_appliedGrid, "Requisitos com script já aplicado");
        AutomationProperties.SetName(_pendingSearch, "Buscar nos requisitos não aplicados");
        AutomationProperties.SetName(_appliedSearch, "Buscar nos requisitos aplicados");
        _pendingSearch.TextChanged += (_, _) => ApplyRows(_pendingGrid, _pendingRows, _pendingSearch, _pendingCount, _pendingEmpty, "Nenhum script pendente.\nTudo que o monitor viu já foi aplicado.");
        _appliedSearch.TextChanged += (_, _) => ApplyRows(_appliedGrid, _appliedRows, _appliedSearch, _appliedCount, _appliedEmpty, "Nenhum script aplicado registrado ainda.\nOs requisitos aparecem aqui depois que o monitor os vê aplicados.");
        _pendingGrid.SelectionChanged += (_, _) => ShowRowDetail(_pendingGrid, _pendingDetailTitle, _pendingDetail, "Pendente");
        _appliedGrid.SelectionChanged += (_, _) => ShowRowDetail(_appliedGrid, _appliedDetailTitle, _appliedDetail, "Aplicado");

        var pendingButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        pendingButtons.Children.Add(_rowExplain);
        pendingButtons.Children.Add(_rowGenerate);
        pendingButtons.Children.Add(_rowIgnore);
        var appliedButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        appliedButtons.Children.Add(_appExplain);
        _pendingTab.Content = Pad(TrackingPage(_pendingSearch, _pendingCount, _pendingGrid, _pendingEmpty, _pendingDetailTitle, pendingButtons, _pendingDetail));
        _appliedTab.Content = Pad(TrackingPage(_appliedSearch, _appliedCount, _appliedGrid, _appliedEmpty, _appliedDetailTitle, appliedButtons, _appliedDetail));

        // ---- aba Ignorados
        var ignGrid = new Grid();
        ignGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        ignGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var ignArea = new Grid();
        ignArea.Children.Add(_ignored);
        _ignoredEmpty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _ignoredEmpty.Text = "Nenhum requisito ignorado.\nQuando você ignorar um requisito, ele aparece aqui e dá para voltar a conferir.";
        ignArea.Children.Add(_ignoredEmpty);
        Place(ignGrid, ignArea, 0, 0);
        Place(ignGrid, _remove, 0, 1);
        _ignoredTab.Content = Pad(ignGrid);

        foreach (var t in new[] { _resultTab, _pendingTab, _appliedTab, _ignoredTab })
        {
            t.SetResourceReference(StyleProperty, "PageTab");
            _tabs.Items.Add(t);
        }
        _tabs.SetResourceReference(StyleProperty, "PageTabs");
        var tabsCard = Card(_tabs, new Thickness(0));
        tabsCard.Padding = new Thickness(12, 8, 12, 12);

        // ---- montagem
        var formCard = Card(form, new Thickness(0, 0, 0, 12));
        var cards = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        cards.Children.Add(SummaryCard("Pendentes", _cardPendingCount, "WarningBrush", _pendingTab));
        cards.Children.Add(SummaryCard("Aplicados", _cardAppliedCount, "SuccessBrush", _appliedTab));
        cards.Children.Add(SummaryCard("Ignorados", _cardIgnoredCount, "TextBrush", _ignoredTab));
        var feedback = new StackPanel();
        feedback.Children.Add(_progress);
        feedback.Children.Add(_banner);
        var close = CloseButton(this);
        var footer = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _status.VerticalAlignment = VerticalAlignment.Center;
        statusRow.Children.Add(_status);
        statusRow.Children.Add(_updated);
        _updated.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var footerButtons = new StackPanel { Orientation = Orientation.Horizontal };
        footerButtons.Children.Add(_refresh);
        footerButtons.Children.Add(close);
        Grid.SetColumn(footerButtons, 1);
        footer.Children.Add(statusRow);
        footer.Children.Add(footerButtons);

        var root = new Grid { Margin = new Thickness(24, 20, 24, 20) };
        for (var i = 0; i < 6; i++)
            root.RowDefinitions.Add(new RowDefinition { Height = i == 4 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        Grid.SetRow(header, 0); Grid.SetRow(formCard, 1); Grid.SetRow(cards, 2); Grid.SetRow(feedback, 3); Grid.SetRow(tabsCard, 4); Grid.SetRow(footer, 5);
        root.Children.Add(header); root.Children.Add(formCard); root.Children.Add(cards); root.Children.Add(feedback); root.Children.Add(tabsCard); root.Children.Add(footer);
        Content = root;

        // ---- eventos
        _explain.Click += async (_, _) => await ExplainAsync();
        _generate.Click += async (_, _) => await GenerateAsync(all: false);
        _generateAll.Click += async (_, _) => await GenerateAsync(all: true);
        _ignore.Click += async (_, _) => await IgnoreAsync(TryReq(out var r) ? r : 0);
        _cancel.Click += (_, _) => _cts?.Cancel();
        _copy.Click += (_, _) =>
        {
            if (_output.Text.Length == 0) { SetStatus("Não há resultado para copiar. Clique em Explicar."); return; }
            try { Clipboard.SetText(_output.Text); SetStatus("Resultado copiado."); }
            catch (System.Runtime.InteropServices.COMException) { SetStatus("Não foi possível acessar a área de transferência."); }
        };
        _openFolder.Click += (_, _) => OpenFolder(_lastFolder);
        _remove.Click += async (_, _) => await UnignoreAsync();
        _ignored.SelectionChanged += (_, _) => _remove.IsEnabled = _ignored.SelectedIndex >= 0;
        _appExplain.Click += async (_, _) => { if (_appliedGrid.SelectedItem is TrackRow row) await ExplainReqAsync(row.Req); };
        _refresh.Click += async (_, _) => await RefreshTrackingAsync();
        _ignored.KeyDown += async (_, e) => { if (e.Key == Key.Delete) { e.Handled = true; await UnignoreAsync(); } };
        _pendingGrid.MouseDoubleClick += async (_, _) => { if (_pendingGrid.SelectedItem is TrackRow row) await ExplainReqAsync(row.Req); };
        _appliedGrid.MouseDoubleClick += async (_, _) => { if (_appliedGrid.SelectedItem is TrackRow row) await ExplainReqAsync(row.Req); };
        _rowExplain.Click += async (_, _) => { if (_pendingGrid.SelectedItem is TrackRow row) await ExplainReqAsync(row.Req); };
        _rowGenerate.Click += async (_, _) => { if (_pendingGrid.SelectedItem is TrackRow row) { _req.Text = row.Req.ToString(); await GenerateAsync(all: false); } };
        _rowIgnore.Click += async (_, _) => { if (_pendingGrid.SelectedItem is TrackRow row) await IgnoreAsync(row.Req, row.Folder); };
        _bannerAction.Click += (_, _) => { var cb = _bannerCallback; HideBanner(); cb?.Invoke(); };
        _bannerTimer.Tick += (_, _) => HideBanner();
        _req.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await ExplainAsync();
        };
        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; await ExplainAsync(); }
            else if (e.Key == Key.F5) { e.Handled = true; await RefreshTrackingAsync(); }
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                var box = _tabs.SelectedItem == _appliedTab ? _appliedSearch : _tabs.SelectedItem == _pendingTab ? _pendingSearch : null;
                if (box is not null) { e.Handled = true; box.Focus(); box.SelectAll(); }
            }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key is >= Key.D1 and <= Key.D4)
            {
                e.Handled = true;
                _tabs.SelectedIndex = e.Key - Key.D1;
            }
        };

        AutomationProperties.SetName(_req, "Número do requisito");
        AutomationProperties.SetName(_histBtn, "Últimos requisitos consultados");
        AutomationProperties.SetName(_genBtn, "Gerar script");
        AutomationProperties.SetName(_explain, "Explicar o requisito");
        AutomationProperties.SetName(_ignore, "Ignorar o requisito do campo");
        AutomationProperties.SetName(_refresh, "Atualizar os acompanhamentos");
        AutomationProperties.SetName(_rowExplain, "Explicar o requisito selecionado");
        AutomationProperties.SetName(_rowGenerate, "Gerar script do requisito selecionado");
        AutomationProperties.SetName(_rowIgnore, "Ignorar o requisito selecionado");
        AutomationProperties.SetName(_appExplain, "Explicar o requisito aplicado selecionado");
        AutomationProperties.SetName(_pendingDetail, "Detalhe do requisito pendente");
        AutomationProperties.SetName(_appliedDetail, "Detalhe do requisito aplicado");
        AutomationProperties.SetName(_ignored, "Requisitos ignorados");
        AutomationProperties.SetName(_output, "Resultado da análise");

        Loaded += async (_, _) =>
        {
            _req.Focus();
            await RefreshTrackingAsync();
            SetStatus("Digite o número do requisito e tecle Enter. Só lê: não grava nada e não altera bancos.");
        };
        Closed += (_, _) => { _cts?.Cancel(); _bannerTimer.Stop(); };
    }

    private static FrameworkElement Pad(UIElement child) => new Border { Padding = new Thickness(0, 10, 0, 0), Child = child };

    /// <summary>Preenche o requisito e ja explica (usado pelos avisos da central).</summary>
    public void ExplainReq(int req)
    {
        _req.Text = req.ToString();
        Activate();
        _ = ExplainAsync();
    }

    // ------------------------------------------------------------ mensagens

    private void SetStatus(string text) => _status.Text = text;

    private void HideBanner()
    {
        _bannerTimer.Stop();
        _banner.Visibility = Visibility.Collapsed;
        _bannerAction.Visibility = Visibility.Collapsed;
        _bannerCallback = null;
    }

    /// <summary>Faixa de resultado perto da acao: cor (alem do texto) por tipo e, se houver, um botao (Desfazer, Abrir pasta).</summary>
    private void ShowBanner(string text, Kind kind, string? actionText = null, Action? action = null, int hideAfterSeconds = 0)
    {
        _bannerTimer.Stop();
        var (back, fore) = kind switch
        {
            Kind.Success => ("SuccessSoftBrush", "SuccessBrush"),
            Kind.Warning => ("WarningSoftBrush", "WarningBrush"),
            Kind.Error => ("DangerSoftBrush", "DangerBrush"),
            _ => ("NeutralSoftBrush", "NeutralBrush")
        };
        _banner.SetResourceReference(Border.BackgroundProperty, back);
        _banner.SetResourceReference(Border.BorderBrushProperty, fore);
        _bannerText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        _bannerText.Text = text;
        AutomationProperties.SetName(_banner, text);
        _bannerCallback = action;
        _bannerAction.Content = actionText;
        _bannerAction.Visibility = actionText is null ? Visibility.Collapsed : Visibility.Visible;
        _banner.Visibility = Visibility.Visible;
        if (hideAfterSeconds > 0) { _bannerTimer.Interval = TimeSpan.FromSeconds(hideAfterSeconds); _bannerTimer.Start(); }
    }

    private bool TryReq(out int req)
    {
        if (int.TryParse(_req.Text.Trim().Replace("Req.", "", StringComparison.OrdinalIgnoreCase).Trim(), out req) && req > 0) return true;
        ShowBanner("Informe o número do requisito (só dígitos).", Kind.Warning, hideAfterSeconds: 6);
        _req.Focus();
        return false;
    }

    private static void OpenFolder(string? folder)
    {
        if (folder is null || !Directory.Exists(folder)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = folder, UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { AppLog.Warn("Nao foi possivel abrir a pasta do script.", ex); }
    }

    // ------------------------------------------------------------ execucao com progresso

    /// <summary>Uma operacao por vez: botoes desligados, barra de progresso e Cancelar enquanto roda.</summary>
    private async Task RunAsync(string status, Func<CancellationToken, Task> work)
    {
        if (_busy) return;
        if (!DdlWatch.IsReady(_settings))
        {
            ShowBanner("Configure o SVN e o MySQL e deixe a conferência de DDL ligada.", Kind.Warning);
            return;
        }
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        SetBusy(true);
        HideBanner();
        SetStatus(status);
        try { await work(ct); }
        catch (OperationCanceledException) { ShowBanner("Operação cancelada.", Kind.Info, hideAfterSeconds: 6); SetStatus("Cancelado."); }
        catch (Exception ex)
        {
            AppLog.Warn("Conferencia de DDL falhou.", ex);
            ShowBanner("Não foi possível concluir: " + ex.Message, Kind.Error);
        }
        finally { SetBusy(false); }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _cancel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        foreach (var b in new Control[] { _explain, _genBtn, _ignore, _refresh }) b.IsEnabled = !busy;
        var has = _pendingGrid.SelectedItem is TrackRow;
        _rowExplain.IsEnabled = _rowGenerate.IsEnabled = _rowIgnore.IsEnabled = has && !busy;
        _appExplain.IsEnabled = _appliedGrid.SelectedItem is TrackRow && !busy;
        AutomationProperties.SetHelpText(_progress, busy ? "Em andamento" : "");
    }

    // ------------------------------------------------------------ explicar

    private Task ExplainAsync() => TryReq(out var req) ? ExplainReqAsync(req) : Task.CompletedTask;

    private async Task ExplainReqAsync(int req)
    {
        _req.Text = req.ToString();
        _history.Remove(req);
        _history.Insert(0, req);
        if (_history.Count > 10) _history.RemoveAt(_history.Count - 1);
        await RunAsync("Consultando SVN, Diário e MySQL…", async ct =>
        {
            var (text, summary) = await DdlWatch.ExplainWithSummaryAsync(_settings, _dataFolder, req, ct);
            _output.Text = text;
            _tabs.SelectedItem = _resultTab;
            ShowSummary(req, summary);
            SetStatus("Pronto. Se o alerta for falso, clique em Ignorar.");
        });
    }

    private void ShowSummary(int req, DdlCore.Analysis.ReqSummary? s)
    {
        _summary.Children.Clear();
        if (s is null) { _summary.Visibility = Visibility.Collapsed; return; }

        var (text, back, fore) = s.Status switch
        {
            DdlCore.Analysis.ReqStatus.Pending => ($"{s.Pending} pendente(s)", "WarningSoftBrush", "WarningBrush"),
            DdlCore.Analysis.ReqStatus.ManualOnly => ("Só conferência manual", "WarningSoftBrush", "WarningBrush"),
            DdlCore.Analysis.ReqStatus.Applied => ("Tudo aplicado", "SuccessSoftBrush", "SuccessBrush"),
            DdlCore.Analysis.ReqStatus.Ignored => ("Ignorado", "NeutralSoftBrush", "NeutralBrush"),
            DdlCore.Analysis.ReqStatus.NoDdl => ("Sem DDL para conferir", "NeutralSoftBrush", "NeutralBrush"),
            DdlCore.Analysis.ReqStatus.NoScript => ("Sem script cadastrado", "WarningSoftBrush", "WarningBrush"),
            DdlCore.Analysis.ReqStatus.NoCommit => ("Nenhum commit encontrado", "NeutralSoftBrush", "NeutralBrush"),
            DdlCore.Analysis.ReqStatus.Error => ("Erro ao consultar", "DangerSoftBrush", "DangerBrush"),
            _ => ("Sem resultado", "NeutralSoftBrush", "NeutralBrush")
        };
        var chip = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 3, 10, 3), HorizontalAlignment = HorizontalAlignment.Left };
        chip.SetResourceReference(Border.BackgroundProperty, back);
        var chipText = new TextBlock { Text = $"Req {req}: {text}", FontWeight = FontWeights.SemiBold, FontSize = 13 };
        chipText.SetResourceReference(TextBlock.ForegroundProperty, fore);
        chip.Child = chipText;
        AutomationProperties.SetName(chip, $"Req {req}: {text}");
        _summary.Children.Add(chip);

        foreach (var f in s.Folders)
        {
            var detail = f.Note ?? $"{f.Pending} pendente(s), {f.Applied} aplicado(s), {f.Manual} para conferir à mão";
            var line = new TextBlock { Text = $"{f.Folder}" + (f.Database is null ? "" : $"  ·  {f.Database}") + $"  ·  {detail}", FontSize = 12, Margin = new Thickness(2, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
            line.SetResourceReference(TextBlock.ForegroundProperty, f.Pending > 0 ? "WarningBrush" : "TextMutedBrush");
            _summary.Children.Add(line);
        }
        _summary.Visibility = Visibility.Visible;
    }

    // ------------------------------------------------------------ gerar script

    private async Task GenerateAsync(bool all)
    {
        var req = 0;
        if (!all && !TryReq(out req)) return;
        await RunAsync(all ? "Conferindo todos os requisitos pendentes e gerando o script…" : "Conferindo o requisito e gerando o script…", async ct =>
        {
            var (message, folder) = all
                ? await DdlWatch.GenerateAllPendingAsync(_settings, _dataFolder, ct)
                : await DdlWatch.GenerateScriptAsync(_settings, _dataFolder, req, ct);
            _output.Text = message;
            _summary.Visibility = Visibility.Collapsed;
            _tabs.SelectedItem = _resultTab;
            _lastFolder = folder;
            _openFolder.IsEnabled = folder is not null;
            if (folder is null) { ShowBanner("Nada a gerar. Veja o motivo no resultado.", Kind.Info, hideAfterSeconds: 10); SetStatus("Nada a gerar."); return; }
            AppLog.Info($"DDL: script {(all ? "de todos os pendentes" : "do req " + req)} gerado em {folder}.");
            ShowBanner("Script gerado. O app só grava o arquivo; revise e rode no Workbench.", Kind.Success, "Abrir pasta", () => OpenFolder(folder));
            SetStatus("Script gerado em " + folder);
        });
    }

    // ------------------------------------------------------------ ignorar / desfazer

    private async Task IgnoreAsync(int req, string? preselectFolder = null)
    {
        if (req <= 0) return;
        var folders = DdlWatch.FolderUrls(_settings).Select(d => d.TrimEnd('/').Split('/').Last()).ToList();
        var answer = IgnoreDialog.Ask(this, req, folders, preselectFolder is null ? null : DdlCore.State.MonitorState.FolderKey(preselectFolder));
        if (answer is null) return;
        try
        {
            var removed = await DdlWatch.IgnoreAsync(_dataFolder, req, answer.Value.Folder, answer.Value.Note, CancellationToken.None);
            var where = answer.Value.Folder ?? "todas as pastas";
            AppLog.Info($"DDL: req {req} ignorado ({where}).");
            ShowBanner($"Req {req} ignorado ({where}). Não será mais conferido nem avisado.", Kind.Success, "Desfazer", async () =>
            {
                await DdlWatch.UnignoreAsync(_dataFolder, req, answer.Value.Folder, CancellationToken.None, removed);
                ShowBanner($"Req {req} voltou a ser conferido.", Kind.Info, hideAfterSeconds: 6);
                await RefreshTrackingAsync();
            }, hideAfterSeconds: 15);
            await RefreshTrackingAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn("Ignorar req falhou.", ex);
            ShowBanner("Não foi possível ignorar: " + ex.Message, Kind.Error);
        }
    }

    private async Task UnignoreAsync()
    {
        if (_ignored.SelectedIndex < 0 || _ignored.SelectedIndex >= _rules.Count) return;
        var r = _rules[_ignored.SelectedIndex];
        try
        {
            await DdlWatch.UnignoreAsync(_dataFolder, r.Req, r.Folder, CancellationToken.None);
            ShowBanner($"Req {r.Req} volta a ser conferido na próxima varredura.", Kind.Success, hideAfterSeconds: 8);
            await RefreshTrackingAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn("Voltar a conferir falhou.", ex);
            ShowBanner("Não foi possível alterar: " + ex.Message, Kind.Error);
        }
    }

    // ------------------------------------------------------------ acompanhamento

    private async Task RefreshTrackingAsync()
    {
        try
        {
            var t = await DdlWatch.TrackingAsync(_dataFolder, CancellationToken.None);
            _rules = await DdlWatch.ListIgnoredAsync(_dataFolder, CancellationToken.None);
            _pendingRows = t.Pending.Select(w => new TrackRow(w.Req, DdlCore.Database.VersionDatabaseMapper.LastSegment(w.Folder), w.PendingDatabase,
                w.PendingObjects.ToList(), w.Author, SvnCommitRow.When(w.Date.LocalDateTime, DateTime.Today), w.Folder)).ToList();
            _appliedRows = t.Applied.Select(a => new TrackRow(a.Req, DdlCore.Database.VersionDatabaseMapper.LastSegment(a.Folder), a.Database,
                a.Objects.ToList(), a.Author, SvnCommitRow.When(a.AppliedAt.LocalDateTime, DateTime.Today), a.Folder)).ToList();
            ApplyRows(_pendingGrid, _pendingRows, _pendingSearch, _pendingCount, _pendingEmpty, "Nenhum script pendente.\nTudo que o monitor viu já foi aplicado.");
            ApplyRows(_appliedGrid, _appliedRows, _appliedSearch, _appliedCount, _appliedEmpty, "Nenhum script aplicado registrado ainda.\nOs requisitos aparecem aqui depois que o monitor os vê aplicados.");
            SetTabHeader(_pendingTab, $"Não aplicados ({t.Pending.Count})", alert: t.Pending.Count > 0);
            SetTabHeader(_appliedTab, $"Aplicados ({t.Applied.Count})");
            SetTabHeader(_ignoredTab, $"Ignorados ({_rules.Count})");
            _cardPendingCount.Text = t.Pending.Count.ToString("N0");
            _cardAppliedCount.Text = t.Applied.Count.ToString("N0");
            _cardIgnoredCount.Text = _rules.Count.ToString("N0");
            _ignored.Items.Clear();
            foreach (var r in _rules)
                _ignored.Items.Add($"Req {r.Req}  ·  {r.Folder ?? AllFolders}  ·  desde {r.Date.LocalDateTime:dd/MM/yyyy}" + (r.Note.Length > 0 ? "  ·  " + r.Note : ""));
            _ignoredEmpty.Visibility = _rules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _updated.Text = "· atualizado às " + DateTime.Now.ToString("HH:mm");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or DdlCore.State.StateException)
        {
            SetStatus("Não foi possível ler o acompanhamento: " + ex.Message);
            ShowBanner("Não foi possível ler o acompanhamento: " + ex.Message, Kind.Error, "Tentar de novo", async () => await RefreshTrackingAsync());
        }
    }

    // ------------------------------------------------------------ pecas das abas

    private static void SetTabHeader(TabItem tab, string text, bool alert = false)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        if (alert)
        {
            var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "WarningBrush");
            sp.Children.Add(dot);
        }
        tab.Header = sp;
        AutomationProperties.SetName(tab, alert ? text + ", com pendências" : text);
    }

    private Border SummaryCard(string label, TextBlock count, string brush, TabItem target)
    {
        count.FontSize = 20;
        count.FontWeight = FontWeights.SemiBold;
        count.Text = "0";
        count.SetResourceReference(TextBlock.ForegroundProperty, brush);
        var text = new TextBlock { Text = label, FontSize = 11 };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var inner = new StackPanel();
        inner.Children.Add(count);
        inner.Children.Add(text);
        var box = new Border { Child = inner, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1), Cursor = Cursors.Hand, Focusable = true, ToolTip = $"Ir para a aba {label}" };
        box.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        box.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        void Go() => _tabs.SelectedItem = target;
        box.MouseLeftButtonUp += (_, _) => Go();
        box.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { Go(); e.Handled = true; } };
        AutomationProperties.SetName(box, $"Ir para a aba {label}");
        return box;
    }

    private static DataGridTemplateColumn PillColumn(string header, string path, double width, string bg, string fg)
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        border.SetValue(Border.PaddingProperty, new Thickness(10, 1, 10, 1));
        border.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        border.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.SetResourceReference(Border.BackgroundProperty, bg);
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(path));
        text.SetBinding(FrameworkElement.ToolTipProperty, new Binding(path));
        text.SetValue(TextBlock.FontSizeProperty, 11.5);
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        text.SetResourceReference(TextBlock.ForegroundProperty, fg);
        border.AppendChild(text);
        return new DataGridTemplateColumn { Header = header, CellTemplate = new DataTemplate { VisualTree = border }, Width = width, SortMemberPath = path };
    }

    private static Style ObjectsStyle()
    {
        var st = new Style(typeof(TextBlock));
        st.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        st.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(nameof(TrackRow.Objects))));
        return st;
    }

    /// <summary>Pagina de uma aba de acompanhamento: busca com contagem, tabela com estado vazio e painel de detalhe.</summary>
    private static Grid TrackingPage(TextBox search, TextBlock count, DataGrid grid, TextBlock empty, TextBlock detailTitle, StackPanel buttons, TextBox detail)
    {
        count.VerticalAlignment = VerticalAlignment.Center;
        count.Margin = new Thickness(12, 0, 0, 0);
        count.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        empty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = false };
        search.Width = 320;
        bar.Children.Add(search);
        bar.Children.Add(count);
        var area = new Grid();
        area.Children.Add(grid);
        area.Children.Add(empty);
        detail.SetResourceReference(Control.BackgroundProperty, "SurfaceBrush");
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6), LastChildFill = true };
        DockPanel.SetDock(buttons, Dock.Right);
        head.Children.Add(buttons);
        head.Children.Add(detailTitle);
        var detailGrid = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        detailGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        detailGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(detail, 1);
        detailGrid.Children.Add(head);
        detailGrid.Children.Add(detail);
        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star), MinHeight = 90 });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 110 });
        Grid.SetRow(area, 1);
        Grid.SetRow(detailGrid, 2);
        page.Children.Add(bar);
        page.Children.Add(area);
        page.Children.Add(detailGrid);
        return page;
    }

    private static void ApplyRows(DataGrid grid, List<TrackRow> rows, TextBox search, TextBlock count, TextBlock empty, string emptyText)
    {
        var q = search.Text.Trim();
        var keep = (grid.SelectedItem as TrackRow)?.Req;
        var shown = rows.Where(r => r.Matches(q)).ToList();
        grid.ItemsSource = shown;
        if (keep is { } k) grid.SelectedItem = shown.FirstOrDefault(r => r.Req == k);
        count.Text = q.Length == 0 ? $"{rows.Count:N0} requisito(s)" : $"{shown.Count:N0} de {rows.Count:N0}";
        empty.Text = rows.Count == 0 ? emptyText : "Nenhum requisito com esse texto.\nApague a busca para ver todos.";
        empty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowRowDetail(DataGrid grid, TextBlock title, TextBox box, string state)
    {
        var row = grid.SelectedItem as TrackRow;
        var has = row is not null;
        if (grid == _pendingGrid) _rowExplain.IsEnabled = _rowGenerate.IsEnabled = _rowIgnore.IsEnabled = has && !_busy;
        else _appExplain.IsEnabled = has && !_busy;
        if (row is null) { title.Text = "Selecione um requisito"; box.Text = ""; return; }
        title.Text = $"Req {row.Req} · {row.Version}";
        box.Text = $"Situação:  {state}{Environment.NewLine}Banco:     {row.Database}{Environment.NewLine}Autor:     {row.Author}{Environment.NewLine}" +
                   $"{(state == "Pendente" ? "Commit:    " : "Aplicado:  ")}{row.DateText}{Environment.NewLine}{Environment.NewLine}" +
                   $"Objetos ({row.ObjectList.Count}):{Environment.NewLine}" + string.Join(Environment.NewLine, row.ObjectList.Select(o => "  " + o));
    }

    private void ShowHistory()
    {
        var menu = new ContextMenu { PlacementTarget = _histBtn, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        if (_history.Count == 0) menu.Items.Add(new MenuItem { Header = "Nenhum requisito consultado ainda", IsEnabled = false });
        foreach (var req in _history)
        {
            var item = new MenuItem { Header = $"Req {req}" };
            var q = req;
            item.Click += (_, _) => { _req.Text = q.ToString(); _req.Focus(); _req.CaretIndex = _req.Text.Length; };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }
}

/// <summary>Janelinha do Ignorar: pasta de versao e motivo (opcional) so aparecem aqui.</summary>
internal sealed class IgnoreDialog : Window
{
    private const string AllFolders = "Todas as pastas";
    private readonly ComboBox _folder = new() { Height = 32, IsEditable = true };
    private readonly TextBox _note = new() { Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
    private (string? Folder, string Note)? _result;

    private IgnoreDialog(Window owner, int req, IEnumerable<string> folders, string? preselect)
    {
        UiKit.StyleDialog(this, owner, $"Ignorar requisito {req}", 520);
        _folder.Items.Add(AllFolders);
        foreach (var f in folders) _folder.Items.Add(f);
        _folder.Text = preselect ?? AllFolders;
        _folder.ToolTip = "Todas as pastas, ou só a pasta de versão escolhida";
        _note.ToolTip = "Motivo (opcional), só para lembrar depois";
        AutomationProperties.SetName(_folder, "Pasta de versão");
        AutomationProperties.SetName(_note, "Motivo");

        var intro = new TextBlock { Text = "O monitor deixa de conferir e avisar este requisito. Só muda o estado do monitor; nenhum banco é alterado. Dá para desfazer logo depois.",
                                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        intro.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var ok = new Button { Content = "Ignorar", Width = 100, Height = 34, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        ok.SetResourceReference(StyleProperty, "PrimaryButton");
        var cancel = new Button { Content = "Cancelar", Width = 100, Height = 34, IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(intro);
        panel.Children.Add(UiKit.FieldLabel("Pasta de versão"));
        panel.Children.Add(_folder);
        var l = UiKit.FieldLabel("Motivo (opcional)");
        l.Margin = new Thickness(0, 12, 0, 4);
        panel.Children.Add(l);
        panel.Children.Add(_note);
        panel.Children.Add(buttons);
        Content = panel;

        ok.Click += (_, _) =>
        {
            var t = _folder.Text.Trim();
            _result = (t.Length == 0 || t.Equals(AllFolders, StringComparison.OrdinalIgnoreCase) ? null : t, _note.Text.Trim());
            DialogResult = true;
        };
        Loaded += (_, _) => _note.Focus();
    }

    public static (string? Folder, string Note)? Ask(Window owner, int req, IEnumerable<string> folders, string? preselect)
    {
        var d = new IgnoreDialog(owner, req, folders, preselect);
        return d.ShowDialog() == true ? d._result : null;
    }
}
