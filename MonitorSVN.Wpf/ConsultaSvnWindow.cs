using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Threading;
using MonitorSVN.Models;
using MonitorSVN.Services;
using static MonitorSVN.UiKit;

namespace MonitorSVN;

/// <summary>
/// Consulta SVN: procura commits no SVN, ao vivo, nos diretorios configurados. Por numero da revisao ou por texto
/// (mensagem, autor, caminho), e mostra revisao, data, autor, versao, situacao no monitor e mensagem; o detalhe do
/// commit tem a mensagem inteira, os arquivos alterados e o "Ver alteracoes" (svn diff). So le o SVN: nada e gravado.
/// </summary>
public sealed class ConsultaSvnWindow : Window
{
    private static readonly (string Text, int Days)[] Periods =
        { ("7 dias", 7), ("30 dias", 30), ("90 dias", 90), ("180 dias", 180), ("1 ano", 365) };

    // buscas recentes e tamanho da janela: so durante a sessao (nada e gravado)
    private static readonly List<string> s_recent = new();
    private static Size? s_lastSize;
    private static (string Path, ListSortDirection Direction)? s_sort;   // ordem escolhida na tabela, lembrada na sessao
    private static int s_group;                                            // 0 sem grupos, 1 por dia, 2 por versao
    private static bool s_detailOpen = true;

    private readonly AppSettings _settings;
    private readonly Func<IEnumerable<LogEntry>>? _monitorEntries;
    private readonly Func<string, string?>? _goToMonitor;
    private readonly TextBox _query = new() { Height = 32, VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "Número da revisão (507109 ou r507109) ou um texto: procura na mensagem do commit, no autor e nos caminhos. Vazio = os commits mais novos. Operadores: autor:felipe versão:379.48 arquivo:.dpk msg:ddl rev:510000-510500. (Ctrl+L)" };
    private readonly Button _search = new() { Content = "Consultar", Width = 110, Height = 32, IsDefault = true, Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _cancel = new() { Content = "Cancelar", Width = 90, Height = 32, Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
    private readonly StackPanel _periodRow = new() { Orientation = Orientation.Horizontal };
    private readonly Dictionary<int, Button> _periodButtons = new();
    private readonly Button _custom = new() { Content = "Escolher…", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 6, 0), FontSize = 12.5,
        ToolTip = "Escolher um intervalo de datas (de / até)" };
    private readonly Button _dirsButton = new() { Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0), FontSize = 12.5,
        ToolTip = "Escolher em quais diretórios monitorados procurar" };
    private readonly Button _help = new() { Content = "?", Width = 26, Height = 28, MinHeight = 0, Padding = new Thickness(0), FontSize = 12.5, Margin = new Thickness(8, 0, 0, 0), ToolTip = "Como usar esta janela" };
    private readonly WrapPanel _recentRow = new() { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly ProgressBar _progress = new() { Height = 3, IsIndeterminate = true, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly DataGrid _grid = ResumoWindow.NewGrid(double.PositiveInfinity);
    private readonly TextBlock _summary = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _filter = new() { Height = 32, Width = 230, VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "Filtra o que já foi carregado: mensagem, autor, versão, revisão e arquivos (Ctrl+F)." };
    private readonly ComboBox _authors = new() { Height = 32, MinWidth = 170, Margin = new Thickness(8, 0, 0, 0), ToolTip = "Mostrar só os commits de um autor" };
    private readonly Button _clearFilters = new() { Content = "Limpar filtros", Height = 28, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Button _export = new() { Content = "Copiar / exportar a lista ▾", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0) };
    private readonly WrapPanel _chips = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly Grid _activity = new() { Height = 44, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock _limitText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _problemText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border _limitBanner;
    private readonly Border _problemBanner;
    private readonly Button _loadMore = new() { Content = "Carregar mais", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(12, 0, 0, 0), FontSize = 12.5 };
    private readonly TextBlock _empty = new() { HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 460 };
    private readonly Button _retry = new() { Content = "Tentar de novo", Height = 32, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly StackPanel _emptyPanel = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _emptyClear = new() { Content = "Limpar filtros", Height = 32, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly TextBlock _detailTitle = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _detailMeta = new() { FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBox _message = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Height = double.NaN, VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(8, 6, 8, 6) };
    private readonly TextBlock _filesLabel = new() { Text = "Arquivos alterados", FontWeight = FontWeights.SemiBold, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _filesSummary = new() { FontSize = 12.5, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBox _fileSearch = new() { Height = 32, Width = 150, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Filtra os arquivos do commit pelo caminho" };
    private readonly ListBox _fileList = new() { FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12.5, BorderThickness = new Thickness(1), SelectionMode = SelectionMode.Extended };
    private readonly TextBlock _filesNote = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 6, 8, 6), Visibility = Visibility.Collapsed };
    private readonly Button _diff = new() { Content = "Ver alterações", Height = 34, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
    private readonly Button _goMonitor = new() { Content = "Ver no monitor", Height = 28, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
    private readonly Button _copy = new() { Content = "Copiar ▾", Height = 34, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
    private readonly Button _jenkins = new() { Content = "Abrir no Jenkins ▾", Height = 28, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly StackPanel _summaryBox;
    private CancellationTokenSource? _cts;
    private int _days = 30;
    private DateOnly? _from, _until;
    private HashSet<string>? _dirs;          // nulo = todos os diretorios configurados
    private string? _versionFilter;
    private string? _authorFilter;
    private ActivityBucket? _bucket;
    private bool _loadingAuthors;
    private int _limit = SvnQuery.DefaultLimit;
    private string _lastText = "";
    private string _lastPeriodText = "";
    private List<SvnCommitRow> _rows = new();
    private List<FileChange> _allFiles = new();
    private ListCollectionView? _view;
    private DateTime _startedAt;
    private bool _busy;
    private readonly string? _dataFolder;
    private ConsultaPrefs _prefs = new();
    private SearchSpec _lastSpec = SearchSpec.Empty;
    private string? _kindFilter;
    private string? _pendingKind;
    private bool _hasSearched;
    private int _progressIndex, _progressTotal;
    private string _progressDir = "";
    private readonly TextBlock _headline = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly WrapPanel _highlights = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly WrapPanel _statusChips = new() { Margin = new Thickness(0, 2, 0, 0) };
    private readonly ComboBox _group = new() { Height = 32, MinWidth = 120, Margin = new Thickness(8, 0, 0, 0), ToolTip = "Agrupar a tabela por dia ou por versão; clique na seta do grupo para recolher" };
    private readonly WrapPanel _specRow = new() { Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly WrapPanel _quickRow = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly StackPanel _extraRows = new();
    private readonly Button _prev = new() { Content = "◀", Width = 32, Height = 28, MinHeight = 0, Padding = new Thickness(0), Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };
    private readonly Button _next = new() { Content = "▶", Width = 32, Height = 28, MinHeight = 0, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0), IsEnabled = false };
    private readonly Button _detailMore = new() { Content = "Mais ▾", Height = 34, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0), ToolTip = "Ver no monitor e abrir no Jenkins" };
    private readonly Button _range = new() { Content = "Alterações entre as 2", Height = 34, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false, Visibility = Visibility.Collapsed };
    private readonly Button _more = new() { Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), FontSize = 12.5,
        ToolTip = "Mostra ou esconde os atalhos, as buscas recentes, os chips de versão e de situação e o gráfico de atividade" };
    private readonly StackPanel _shortcutsBox = new();
    private readonly StackPanel _moreResults = new();
    private readonly TextBlock _queryHint = new() { Text = "Revisão ou texto: 507109  ·  autor:felipe  ·  versão:379.48  ·  msg:ddl  ·  arquivo:.dpk", IsHitTestVisible = false, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 9, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private static bool s_moreOpen;
    private readonly CheckBox _byFolder = new() { Content = "Por pasta", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
    private readonly Button _detailToggle = new() { Height = 28, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 8, 0) };
    private readonly GridSplitter _splitter = new() { Height = 6, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
        ResizeDirection = GridResizeDirection.Rows, ResizeBehavior = GridResizeBehavior.PreviousAndNext, Background = System.Windows.Media.Brushes.Transparent, Cursor = Cursors.SizeNS,
        ToolTip = "Arraste para dar mais espaço à tabela ou ao detalhe" };
    private readonly RowDefinition _detailRow = new() { Height = new GridLength(2, GridUnitType.Star), MinHeight = 170 };
    private FrameworkElement? _detailBox;

    /// <param name="monitorEntries">Lista atual do monitor (para mostrar a situacao de cada commit); nulo = sem a coluna.</param>
    /// <param name="goToMonitor">Seleciona a revisao na lista principal; devolve uma mensagem de aviso, ou nulo se deu certo.</param>
    public ConsultaSvnWindow(Window owner, AppSettings settings, Func<IEnumerable<LogEntry>>? monitorEntries = null, Func<string, string?>? goToMonitor = null, string? dataFolder = null)
    {
        _settings = settings;
        _dataFolder = dataFolder;
        _prefs = ConsultaView.LoadPrefs(dataFolder);
        _monitorEntries = monitorEntries;
        _goToMonitor = goToMonitor;
        _limitBanner = Banner("WarningSoftBrush", "WarningBrush", _limitText);
        DockPanel.SetDock(_loadMore, Dock.Right);
        _limitBanner.Child = null;   // o texto sai da faixa para entrar ao lado do botao
        _limitBanner.Child = new DockPanel { LastChildFill = true, Children = { _loadMore, _limitText } };
        _problemBanner = Banner("DangerSoftBrush", "DangerBrush", _problemText);
        UiKit.StyleTool(this, "Consulta SVN", 1100, 700, 800, 480);
        if (s_lastSize is { } last)
        {
            var work = SystemParameters.WorkArea;
            Width = Math.Max(MinWidth, Math.Min(last.Width, work.Width - 40));
            Height = Math.Max(MinHeight, Math.Min(last.Height, work.Height - 40));
        }

        // ---- busca: campo, consultar/cancelar
        var bar = new Grid();
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_search, 1);
        Grid.SetColumn(_cancel, 2);
        _queryHint.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var queryHost = new Grid();
        queryHost.Children.Add(_query);
        queryHost.Children.Add(_queryHint);
        bar.Children.Add(queryHost);
        bar.Children.Add(_search);
        bar.Children.Add(_cancel);

        // ---- periodo (botoes + escolher), diretorios, ajuda e exemplos
        var options = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = true };
        var periodLabel = new TextBlock { Text = "Período", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        periodLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _periodRow.Children.Add(periodLabel);
        foreach (var (text, days) in Periods)
        {
            var b = new Button { Content = text, Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 6, 0), FontSize = 12.5,
                ToolTip = "Até onde olhar para trás na busca por texto e na lista dos mais novos. Não vale para o número da revisão." };
            var d = days;
            b.Click += (_, _) => { _days = d; _from = _until = null; UpdatePeriodButtons(); };
            _periodButtons[days] = b;
            _periodRow.Children.Add(b);
        }
        _custom.Click += (_, _) => PickPeriod();
        _periodRow.Children.Add(_custom);
        _dirsButton.Click += (_, _) => ShowDirectories();
        _periodRow.Children.Add(_dirsButton);
        _periodRow.Children.Add(_help);
        UpdatePeriodButtons();
        UpdateDirsButton();
        DockPanel.SetDock(_more, Dock.Right);
        options.Children.Add(_more);
        options.Children.Add(_periodRow);

        // ---- resumo, filtros, chips de versao e grafico de atividade
        _summary.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var filterBar = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = false };
        DockPanel.SetDock(_export, Dock.Right);
        filterBar.Children.Add(_export);
        var filterHint = new TextBlock { Text = "Filtrar nesta lista", IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        filterHint.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _filter.TextChanged += (_, _) => filterHint.Visibility = _filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var filterHost = new Grid();
        filterHost.Children.Add(_filter);
        filterHost.Children.Add(filterHint);
        filterBar.Children.Add(filterHost);
        filterBar.Children.Add(_authors);
        filterBar.Children.Add(_group);
        filterBar.Children.Add(_clearFilters);
        var summaryBox = new StackPanel { Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
        _headline.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var summaryLine = new WrapPanel();
        _headline.Margin = new Thickness(12, 0, 0, 0);
        summaryLine.Children.Add(_summary);
        summaryLine.Children.Add(_headline);
        summaryBox.Children.Add(summaryLine);
        summaryBox.Children.Add(filterBar);
        _moreResults.Children.Add(_highlights);
        _moreResults.Children.Add(_chips);
        _moreResults.Children.Add(_statusChips);
        _moreResults.Children.Add(_activity);
        summaryBox.Children.Add(_moreResults);
        _summaryBox = summaryBox;

        // ---- grade
        var revStyle = new Style(typeof(TextBlock));
        revStyle.Setters.Add(new Setter(TextBlock.FontFamilyProperty, new System.Windows.Media.FontFamily("Consolas")));
        revStyle.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
        _grid.SelectionMode = DataGridSelectionMode.Extended;
        _grid.Columns.Add(new DataGridTextColumn { Header = "Revisão", Binding = new Binding(nameof(SvnCommitRow.Revision)), Width = 90, ElementStyle = revStyle });
        var todayStyle = new Style(typeof(TextBlock));
        var today = new DataTrigger { Binding = new Binding(nameof(SvnCommitRow.IsToday)), Value = true };
        today.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
        todayStyle.Triggers.Add(today);
        _grid.Columns.Add(new DataGridTextColumn { Header = "Data", Binding = new Binding(nameof(SvnCommitRow.WhenText)), Width = 120, SortMemberPath = nameof(SvnCommitRow.Timestamp), ElementStyle = todayStyle });
        ResumoWindow.AddColumn(_grid, "Autor", nameof(SvnCommitRow.Author), 140);
        var countStyle = new Style(typeof(TextBlock));
        countStyle.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right));
        _grid.Columns.Add(new DataGridTextColumn { Header = "Arq.", Binding = new Binding(nameof(SvnCommitRow.FileCount)), Width = 60, ElementStyle = countStyle });
        _grid.Columns.Add(new DataGridTemplateColumn { Header = "Versão", CellTemplate = VersionTemplate(), Width = 190, SortMemberPath = nameof(SvnCommitRow.Versions) });
        _grid.Columns.Add(new DataGridTemplateColumn { Header = "No monitor", CellTemplate = MonitorTemplate(), Width = 150, SortMemberPath = nameof(SvnCommitRow.MonitorText),
            Visibility = monitorEntries is null ? Visibility.Collapsed : Visibility.Visible });
        _grid.Columns.Add(new DataGridTemplateColumn { Header = "Mensagem", CellTemplate = MessageTemplate(_filter), Width = new DataGridLength(1, DataGridLengthUnitType.Star), SortMemberPath = nameof(SvnCommitRow.Message) });
        _grid.RowHeight = double.NaN;
        _grid.GridLinesVisibility = DataGridGridLinesVisibility.None;   // sem linhas entre os commits
        _grid.MinRowHeight = 32;
        _grid.VerticalAlignment = VerticalAlignment.Stretch;
        _grid.SelectionChanged += (_, _) => OnSelected();
        _grid.GroupStyle.Add(BuildGroupStyle());
        // a ordem escolhida no cabecalho vale para as proximas consultas da sessao
        _grid.Sorting += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
        {
            s_sort = _view is { SortDescriptions.Count: > 0 } v ? (v.SortDescriptions[0].PropertyName, v.SortDescriptions[0].Direction) : null;
        }), DispatcherPriority.Background);
        _grid.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(_grid, d) is DataGridRow) OpenDiff();
        };
        _grid.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && _grid.SelectedItem is SvnCommitRow) { CopyRevision(); e.Handled = true; }
        };

        // estado vazio sobre a grade
        _empty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _emptyPanel.Children.Add(_empty);
        _emptyPanel.Children.Add(_retry);
        _emptyPanel.Children.Add(_emptyClear);
        _emptyClear.Click += (_, _) => ClearFilters();
        var listArea = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        listArea.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        listArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        listArea.Children.Add(_grid);
        _emptyPanel.IsHitTestVisible = true;
        listArea.Children.Add(_emptyPanel);
        _limitBanner.Margin = new Thickness(0, 6, 0, 0);
        Grid.SetRow(_limitBanner, 1);
        listArea.Children.Add(_limitBanner);

        // ---- detalhe: titulo, botoes, mensagem e arquivos
        _detailMeta.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _diff.SetResourceReference(StyleProperty, "PrimaryButton");
        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        actions.Children.Add(_diff);
        actions.Children.Add(_copy);
        actions.Children.Add(_detailMore);
        actions.Children.Add(_range);
        var titleBox = new StackPanel();
        titleBox.Children.Add(_detailTitle);
        titleBox.Children.Add(_detailMeta);
        var nav = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        nav.Children.Add(_prev);
        nav.Children.Add(_next);
        DockPanel.SetDock(nav, Dock.Right);
        var titleRow = new DockPanel { LastChildFill = true };
        titleRow.Children.Add(nav);
        titleRow.Children.Add(titleBox);
        var detailHead = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        detailHead.Children.Add(titleRow);
        detailHead.Children.Add(actions);
        _message.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        _fileList.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        _fileList.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        _fileList.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
        _fileList.ItemTemplate = FileTemplate();
        _fileList.Height = double.NaN;
        _fileList.ToolTip = "Duplo clique (ou Enter) abre só as alterações deste arquivo";
        _fileList.GroupStyle.Add(new GroupStyle { HeaderTemplate = Template(
            @"<TextBlock FontWeight=""SemiBold"" Margin=""0,6,0,2"" Foreground=""{DynamicResource TextMutedBrush}"" FontFamily=""Segoe UI""><Run Text=""{Binding Name, Mode=OneWay}""/><Run Text="" (""/><Run Text=""{Binding ItemCount, Mode=OneWay}""/><Run Text="")""/></TextBlock>") });
        _filesNote.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var msgLabel = new TextBlock { Text = "Mensagem", FontWeight = FontWeights.SemiBold, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 4) };
        msgLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _filesLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _filesSummary.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var filesHead = new DockPanel { Margin = new Thickness(0, 0, 0, 4), LastChildFill = true };
        DockPanel.SetDock(_fileSearch, Dock.Right);
        DockPanel.SetDock(_byFolder, Dock.Right);
        DockPanel.SetDock(_filesLabel, Dock.Left);
        filesHead.Children.Add(_fileSearch);
        filesHead.Children.Add(_byFolder);
        filesHead.Children.Add(_filesLabel);
        filesHead.Children.Add(_filesSummary);
        var filesBox = new Grid();
        filesBox.Children.Add(_fileList);
        filesBox.Children.Add(_filesNote);
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Place(body, msgLabel, 0, 0);
        Place(body, _message, 0, 1);
        Place(body, filesHead, 2, 0);
        Place(body, filesBox, 2, 1);
        var detail = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        detail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        detail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Place(detail, detailHead, 0, 0);
        Place(detail, body, 0, 1);

        // ---- rodape
        var close = CloseButton(this);
        var footer = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        Grid.SetColumn(_detailToggle, 1);
        Grid.SetColumn(close, 2);
        footer.Children.Add(_status);
        footer.Children.Add(_detailToggle);
        footer.Children.Add(close);

        var root = new Grid { Margin = new Thickness(20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                       // 0 rotulo
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                       // 1 campo e botoes
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                       // 2 periodo e exemplos
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                       // 3 buscas recentes
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                       // 4 progresso
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                       // 5 resumo, filtros e grafico
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                       // 6 avisos
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star), MinHeight = 120 }); // 7 tabela
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                       // 8 divisor
        root.RowDefinitions.Add(_detailRow);                                                                           // 9 detalhe
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                       // 10 rodape
        var banners = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        banners.Children.Add(_problemBanner);
        Place(root, bar, 0, 1);
        Place(root, options, 0, 2);
        _extraRows.Children.Add(_specRow);
        _extraRows.Children.Add(_shortcutsBox);
        Place(root, _extraRows, 0, 3);
        Place(root, _progress, 0, 4);
        Place(root, summaryBox, 0, 5);
        Place(root, banners, 0, 6);
        Place(root, listArea, 0, 7);
        Place(root, _splitter, 0, 8);
        Place(root, detail, 0, 9);
        Place(root, footer, 0, 10);
        _detailBox = detail;
        // cabecalho padrao no topo; o restante ocupa o espaco que sobra
        var page = new DockPanel { LastChildFill = true };
        var head = Header("Consulta SVN", "Procura commits nos diretórios monitorados, ao vivo, por revisão ou por texto. Só lê o SVN.");
        head.Margin = new Thickness(20, 20, 20, 0);
        DockPanel.SetDock(head, Dock.Top);
        page.Children.Add(head);
        page.Children.Add(root);
        Content = page;

        // ---- eventos
        _search.SetResourceReference(StyleProperty, "PrimaryButton");
        _search.Click += async (_, _) => await SearchAsync();
        _cancel.Click += (_, _) => _cts?.Cancel();
        _retry.Click += async (_, _) => await SearchAsync();
        _loadMore.Click += async (_, _) => await SearchAsync(more: true);
        _copy.Click += (_, _) => ShowCopyMenu();
        _more.Click += (_, _) => { s_moreOpen = !s_moreOpen; ApplyMore(); };
        _jenkins.Click += (_, _) => OpenJenkins();
        _diff.Click += (_, _) => OpenDiff();
        _goMonitor.Click += (_, _) => GoToMonitor();
        _detailMore.Click += (_, _) => ShowDetailMenu();
        _export.Click += (_, _) => ShowExportMenu();
        _help.Click += (_, _) => ShowHelp();
        _clearFilters.Click += (_, _) => ClearFilters();
        _prev.Click += (_, _) => GoNeighbor(older: true);
        _next.Click += (_, _) => GoNeighbor(older: false);
        _range.Click += (_, _) => OpenRangeDiff();
        _byFolder.Click += (_, _) => ShowFiles();
        _detailToggle.Click += (_, _) => ToggleDetail();
        _query.TextChanged += (_, _) => { _queryHint.Visibility = _query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; RebuildSpecChips(); };
        foreach (var g in new[] { "Sem grupos", "Agrupar por dia", "Agrupar por versão" }) _group.Items.Add(g);
        _group.SelectedIndex = Math.Clamp(s_group, 0, 2);
        _group.SelectionChanged += (_, _) => { s_group = _group.SelectedIndex; ApplyGrouping(); };
        _fileList.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject d && ItemsControl.ContainerFromElement(_fileList, d) is ListBoxItem) OpenFileDiff();
        };
        _fileList.KeyDown += (_, e) => { if (e.Key == Key.Enter && _fileList.SelectedItem is FileChange) { e.Handled = true; OpenFileDiff(); } };
        _filter.TextChanged += (_, _) => ApplyView();
        _fileSearch.TextChanged += (_, _) => ShowFiles();
        _authors.SelectionChanged += (_, _) =>
        {
            if (_loadingAuthors) return;
            _authorFilter = (_authors.SelectedItem as ComboBoxItem)?.Tag as string;
            ApplyView();
        };
        _clock.Tick += (_, _) => UpdateElapsed();
        _query.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) e.Handled = true;   // Enter e tratado pelo botao padrao
            else if (e.Key == Key.Escape && _query.Text.Length > 0 && !_busy) { _query.Clear(); e.Handled = true; }
        };
        _filter.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _filter.Text.Length > 0) { _filter.Clear(); e.Handled = true; }
        };
        PreviewKeyDown += async (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.Left or Key.Right && Keyboard.Modifiers == ModifierKeys.Alt) { e.Handled = true; GoNeighbor(older: key == Key.Left); }
            else if (key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && Keyboard.FocusedElement is not TextBox && TryPasteRevision())
            {
                e.Handled = true;
                if (!_busy) await SearchAsync();
            }
            else if (key == Key.D && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; ToggleDetail(); }
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                var target = _summaryBox.Visibility == Visibility.Visible ? _filter : _query;
                target.Focus(); target.SelectAll(); e.Handled = true;
            }
            else if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control) { _query.Focus(); _query.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.F5) { e.Handled = true; if (!_busy) await SearchAsync(); }
            else if (e.Key == Key.Escape && _busy) { _cts?.Cancel(); e.Handled = true; }   // Esc cancela a consulta; sem consulta, fecha a janela
        };
        foreach (var (el, name) in new (DependencyObject, string)[]
        {
            (_query, "Revisão ou texto"), (_search, "Consultar o SVN"), (_cancel, "Cancelar a consulta"), (_grid, "Commits encontrados"),
            (_message, "Mensagem do commit"), (_fileList, "Arquivos alterados pelo commit"), (_copy, "Copiar revisão, mensagem, linha de chat ou arquivos do commit"),
            (_more, "Mostrar ou esconder mais filtros"), (_jenkins, "Abrir a versão do commit no Jenkins"), (_retry, "Tentar a consulta de novo"),
            (_filter, "Filtrar dentro dos resultados"), (_authors, "Filtrar por autor"), (_export, "Copiar ou exportar os commits"),
            (_diff, "Ver as alterações do commit"), (_goMonitor, "Ver o commit na lista do monitor"), (_help, "Ajuda da Consulta SVN"),
            (_fileSearch, "Filtrar os arquivos do commit"), (_custom, "Escolher um intervalo de datas"),
            (_dirsButton, "Escolher os diretórios da consulta"), (_loadMore, "Carregar mais commits"), (_clearFilters, "Limpar os filtros"),
            (_prev, "Ir para o commit anterior da mesma versão"), (_next, "Ir para o próximo commit da mesma versão"), 
            (_range, "Ver as alterações entre os dois commits selecionados"), (_detailMore, "Mais ações do commit"), (_byFolder, "Agrupar os arquivos por pasta"), (_group, "Agrupar a tabela"),
            (_detailToggle, "Mostrar ou esconder o detalhe do commit"),
        })
            System.Windows.Automation.AutomationProperties.SetName(el, name);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_status, System.Windows.Automation.AutomationLiveSetting.Polite);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_summary, System.Windows.Automation.AutomationLiveSetting.Polite);

        _shortcutsBox.Children.Add(_quickRow);
        _shortcutsBox.Children.Add(_recentRow);
        ShowInitial();
        OnSelected();
        RebuildRecent();
        RebuildQuick();
        RebuildSpecChips();
        ApplyDetailOpen();
        ApplyMore();
        Loaded += (_, _) => _query.Focus();
        Closed += (_, _) =>
        {
            _cts?.Cancel(); _clock.Stop();
            if (WindowState == WindowState.Normal) s_lastSize = new Size(Width, Height);
        };
    }

    private static Border Banner(string bg, string fg, TextBlock text)
    {
        text.SetResourceReference(TextBlock.ForegroundProperty, fg);
        var b = new Border { Child = text, CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
        b.SetResourceReference(Border.BackgroundProperty, bg);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(b, System.Windows.Automation.AutomationLiveSetting.Polite);
        return b;
    }

    // ------------------------------------------------------------ modelos das colunas e da lista de arquivos

    private static void Tint(DataTemplate tpl, string property, object value, string bg, string fg, string? pill = "Pill", string? txt = "PillText")
    {
        var t = new DataTrigger { Binding = new Binding(property), Value = value };
        t.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(bg), pill));
        t.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension(fg), txt));
        tpl.Triggers.Add(t);
    }

    /// <summary>Versao em etiqueta (as varias versoes de um commit ficam juntas, separadas por virgula).</summary>
    private static DataTemplate VersionTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border), "Pill");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        border.SetValue(Border.PaddingProperty, new Thickness(10, 1, 10, 1));
        border.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        border.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.SetResourceReference(Border.BackgroundProperty, "PrimarySoftBrush");
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(nameof(SvnCommitRow.Versions)));
        text.SetValue(TextBlock.FontSizeProperty, 12.5);
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        text.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(SvnCommitRow.Versions)));
        text.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryBrush");
        border.AppendChild(text);
        var tpl = new DataTemplate { VisualTree = border };
        // sem versao reconhecida: sem etiqueta
        var none = new DataTrigger { Binding = new Binding(nameof(SvnCommitRow.Versions)), Value = "" };
        none.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "Pill"));
        tpl.Triggers.Add(none);
        return tpl;
    }

    /// <summary>Situacao do commit na lista do monitor, em etiqueta colorida (erro, em andamento, pendente, gerado, ignorado ou fora).</summary>
    private static DataTemplate MonitorTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border), "Pill");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        border.SetValue(Border.PaddingProperty, new Thickness(10, 1, 10, 1));
        border.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        border.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        var text = new FrameworkElementFactory(typeof(TextBlock), "PillText");
        text.SetBinding(TextBlock.TextProperty, new Binding(nameof(SvnCommitRow.MonitorText)));
        text.SetValue(TextBlock.FontSizeProperty, 12.5);
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        text.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(SvnCommitRow.MonitorText)));
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        border.AppendChild(text);
        var tpl = new DataTemplate { VisualTree = border };
        var k = nameof(SvnCommitRow.MonitorKind);
        Tint(tpl, k, "err", "DangerSoftBrush", "DangerBrush");
        Tint(tpl, k, "progress", "PrimarySoftBrush", "PrimaryBrush");
        Tint(tpl, k, "warn", "WarningSoftBrush", "WarningBrush");
        Tint(tpl, k, "ok", "SuccessSoftBrush", "SuccessBrush");
        Tint(tpl, k, "neutral", "NeutralSoftBrush", "NeutralBrush");
        var none = new DataTrigger { Binding = new Binding(nameof(SvnCommitRow.MonitorText)), Value = "" };
        none.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "Pill"));
        tpl.Triggers.Add(none);
        return tpl;
    }

    /// <summary>Primeira linha da mensagem, com o trecho do filtro em destaque; a mensagem inteira vai no tooltip.</summary>
    private static DataTemplate MessageTemplate(TextBox filter)
    {
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(Highlight.TextProperty, new Binding(nameof(SvnCommitRow.MessageFirstLine)));
        text.SetBinding(Highlight.TermProperty, new Binding(nameof(TextBox.Text)) { Source = filter, Mode = BindingMode.OneWay });
        text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        text.SetValue(FrameworkElement.MaxHeightProperty, 38.0);
        text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        text.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 0, 6, 0));
        text.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(SvnCommitRow.Message)));
        return new DataTemplate { VisualTree = text };
    }

    /// <summary>Um arquivo do commit: etiqueta com a acao (A, M, D, R) e o caminho.</summary>
    private static DataTemplate FileTemplate()
    {
        var row = new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var pill = new FrameworkElementFactory(typeof(Border), "Pill");
        pill.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        pill.SetValue(Border.WidthProperty, 22.0);
        pill.SetValue(Border.MarginProperty, new Thickness(0, 1, 8, 1));
        pill.SetResourceReference(Border.BackgroundProperty, "NeutralSoftBrush");
        var letter = new FrameworkElementFactory(typeof(TextBlock), "PillText");
        letter.SetBinding(TextBlock.TextProperty, new Binding(nameof(FileChange.Action)));
        letter.SetValue(TextBlock.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        letter.SetValue(TextBlock.FontWeightProperty, FontWeights.Bold);
        letter.SetResourceReference(TextBlock.ForegroundProperty, "NeutralBrush");
        letter.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(FileChange.ActionText)));
        pill.AppendChild(letter);
        var path = new FrameworkElementFactory(typeof(TextBlock));
        path.SetBinding(TextBlock.TextProperty, new Binding(nameof(FileChange.Path)));
        path.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        row.AppendChild(pill);
        row.AppendChild(path);
        var tpl = new DataTemplate { VisualTree = row };
        var a = nameof(FileChange.Action);
        Tint(tpl, a, "A", "SuccessSoftBrush", "SuccessBrush");
        Tint(tpl, a, "M", "PrimarySoftBrush", "PrimaryBrush");
        Tint(tpl, a, "D", "DangerSoftBrush", "DangerBrush");
        Tint(tpl, a, "R", "WarningSoftBrush", "WarningBrush");
        return tpl;
    }

    // ------------------------------------------------------------ periodo, diretorios, buscas recentes, ajuda

    /// <summary>Estado escolhido: "✓" com fundo suave e borda azul (o azul cheio fica so para as acoes principais).</summary>
    private static void Mark(Button b, bool on)
    {
        var text = (b.Content as string ?? "").TrimStart('✓', ' ');
        b.Content = on ? "✓ " + text : text;
        if (on) { b.SetResourceReference(BackgroundProperty, "PrimarySoftBrush"); b.SetResourceReference(BorderBrushProperty, "PrimaryBrush"); }
        else { b.ClearValue(BackgroundProperty); b.ClearValue(BorderBrushProperty); }
    }

    private void UpdatePeriodButtons()
    {
        foreach (var (days, b) in _periodButtons)
        {
            var on = days == _days && _from is null;
            System.Windows.Automation.AutomationProperties.SetName(b, $"Período: {((string)b.Content).TrimStart('✓', ' ')}{(on ? " (selecionado)" : "")}");
            Mark(b, on);
        }
        var custom = _from is not null && _until is not null;
        _custom.Content = custom ? $"{_from:dd/MM/yy} a {_until:dd/MM/yy}" : "Escolher…";
        Mark(_custom, custom);
    }

    private void PickPeriod()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var dlg = new Window();
        StyleDialog(dlg, this, "Escolher período", 380);
        var from = new DatePicker { SelectedDate = (_from ?? today.AddDays(-_days)).ToDateTime(TimeOnly.MinValue), DisplayDateEnd = DateTime.Today, Margin = new Thickness(0, 0, 0, 10) };
        var until = new DatePicker { SelectedDate = (_until ?? today).ToDateTime(TimeOnly.MinValue), DisplayDateEnd = DateTime.Today };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
        error.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        var ok = new Button { Content = "Usar período", Height = 32, Padding = new Thickness(16, 0, 16, 0), IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        ok.SetResourceReference(StyleProperty, "PrimaryButton");
        var cancel = new Button { Content = "Cancelar", Height = 32, Padding = new Thickness(16, 0, 16, 0), IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0), Children = { ok, cancel } };
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(FieldLabel("De"));
        panel.Children.Add(from);
        panel.Children.Add(FieldLabel("Até (inclusive)"));
        panel.Children.Add(until);
        panel.Children.Add(error);
        panel.Children.Add(buttons);
        dlg.Content = panel;
        ok.Click += (_, _) =>
        {
            if (from.SelectedDate is not { } f || until.SelectedDate is not { } u) { error.Text = "Escolha as duas datas."; error.Visibility = Visibility.Visible; return; }
            if (f > u) { error.Text = "A data inicial é depois da final."; error.Visibility = Visibility.Visible; return; }
            _from = DateOnly.FromDateTime(f); _until = DateOnly.FromDateTime(u);
            dlg.DialogResult = true;
        };
        if (dlg.ShowDialog() == true) UpdatePeriodButtons();
    }

    private void UpdateDirsButton()
    {
        var total = _settings.Directories.Count;
        _dirsButton.Visibility = total > 1 ? Visibility.Visible : Visibility.Collapsed;
        _dirsButton.Content = _dirs is null ? "Diretórios: todos ▾" : $"Diretórios: {_dirs.Count} de {total} ▾";
        Mark(_dirsButton, _dirs is not null);
    }

    private void ShowDirectories()
    {
        var menu = new ContextMenu { PlacementTarget = _dirsButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, StaysOpen = false };
        var all = new MenuItem { Header = "Todos os diretórios", IsCheckable = true, IsChecked = _dirs is null, StaysOpenOnClick = true };
        var items = new List<MenuItem>();
        void Sync()
        {
            var picked = items.Where(i => i.IsChecked).Select(i => (string)i.Tag).ToList();
            _dirs = picked.Count == 0 || picked.Count == items.Count ? null : new HashSet<string>(picked);
            all.IsChecked = _dirs is null;
            UpdateDirsButton();
        }
        all.Click += (_, _) =>
        {
            foreach (var i in items) i.IsChecked = true;
            all.IsChecked = true; _dirs = null; UpdateDirsButton();
        };
        menu.Items.Add(all);
        menu.Items.Add(new Separator());
        foreach (var d in _settings.Directories)
        {
            var item = new MenuItem { Header = d.Replace("_", "__"), Tag = d, IsCheckable = true, IsChecked = _dirs is null || _dirs.Contains(d), StaysOpenOnClick = true };
            item.Click += (_, _) =>
            {
                // nunca deixa a consulta sem diretorio: se desmarcou o ultimo, volta para todos
                if (items.All(i => !i.IsChecked)) foreach (var i in items) i.IsChecked = true;
                Sync();
            };
            items.Add(item);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void RememberSearch(string text)
    {
        if (text.Length == 0) return;
        s_recent.RemoveAll(t => string.Equals(t, text, StringComparison.OrdinalIgnoreCase));
        s_recent.Insert(0, text);
        if (s_recent.Count > 8) s_recent.RemoveRange(8, s_recent.Count - 8);
        RebuildRecent();
    }

    private void RebuildRecent()
    {
        _recentRow.Children.Clear();
        _recentRow.Visibility = s_recent.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (s_recent.Count == 0) return;
        var lbl = new TextBlock { Text = "Recentes", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 4), FontSize = 12.5 };
        lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _recentRow.Children.Add(lbl);
        foreach (var t in s_recent)
        {
            var text = t;
            var chip = new Button { Content = t.Length > 28 ? t[..27] + "…" : t, Height = 28, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 4), FontSize = 12.5,
                ToolTip = $"Consultar de novo: {t}" };
            System.Windows.Automation.AutomationProperties.SetName(chip, "Busca recente " + t);
            chip.Click += async (_, _) => { if (_busy) return; _query.Text = text; await SearchAsync(); };
            _recentRow.Children.Add(chip);
        }
        var clear = new Button { Content = "limpar histórico", Height = 28, MinHeight = 0, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(2, 0, 0, 4), FontSize = 12.5,
            BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent, ToolTip = "Esquece as buscas recentes desta sessão" };
        clear.SetResourceReference(Control.ForegroundProperty, "TextMutedBrush");
        clear.Click += (_, _) => { s_recent.Clear(); RebuildRecent(); };
        _recentRow.Children.Add(clear);
    }

    private void ShowHelp()
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 420, Text =
            "• Número (507109 ou r507109): mostra aquela revisão.\n" +
            "• Texto: procura na mensagem, no autor e nos caminhos; vazio = os commits mais novos.\n" +
            "• Operadores: autor:felipe · versão:379.48 · arquivo:.dpk · msg:ddl · rev:510000-510500 (use aspas para várias palavras: msg:\"novo frete\"). Cada um vira um chip com ✕.\n" +
            "• Atalhos de busca: Hoje, Meus commits, Com erro no monitor e ☆ Salvar busca (favoritos).\n" +
            "• Período, Escolher… e Diretórios limitam o que o SVN procura.\n" +
            "• Filtrar, autor, versão e o gráfico refinam o que já foi carregado (sem consultar de novo).\n" +
            "• Ver alterações abre o diff do commit; Ver no monitor seleciona a revisão na lista principal.\n" +
            "• Ctrl+clique / Shift+clique seleciona vários commits para copiar ou exportar.\n" +
            "• Duplo clique num arquivo abre só o diff dele; com 2 commits selecionados, \"Alterações entre as 2\" mostra o diff acumulado.\n" +
            "• Atalhos: Ctrl+L busca · Ctrl+F filtrar · F5 consultar de novo · Alt+← → commit anterior/próximo da versão · Ctrl+D detalhe · Ctrl+V cola uma revisão e consulta · Esc cancela ou fecha.\n" +
            "A janela só lê o SVN: nada é gravado." };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var box = new Border { Child = text, Padding = new Thickness(14), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6) };
        box.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        box.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        new System.Windows.Controls.Primitives.Popup { PlacementTarget = _help, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, StaysOpen = false, Child = box, IsOpen = true };
    }

    // ------------------------------------------------------------ consulta

    private void SetStatus(string text) => _status.Text = text;

    private void ShowEmpty(string text, bool retry = false)
    {
        _empty.Text = text;
        _retry.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        _emptyClear.Visibility = Visibility.Collapsed;
        _emptyPanel.Visibility = Visibility.Visible;
    }

    private void ShowInitial()
    {
        _summaryBox.Visibility = Visibility.Collapsed;
        ShowEmpty("Digite um número de revisão (507109 ou r507109) ou um texto e clique em Consultar.\nDeixe vazio para ver os commits mais novos.\nOperadores: autor:felipe  versão:379.48  arquivo:.dpk  msg:ddl  rev:510000-510500");
        SetStatus("");
    }

    private void UpdateElapsed()
    {
        var s = (int)(DateTime.Now - _startedAt).TotalSeconds;
        SetStatus(_progressTotal > 1 ? ConsultaView.NowText(_progressIndex, _progressTotal, _progressDir, s) : $"Consultando o SVN… {s} s");
    }

    private string PeriodDescription() =>
        _from is { } f && _until is { } u ? $"de {f:dd/MM/yyyy} a {u:dd/MM/yyyy}" : $"nos últimos {(_days >= 365 ? "12 meses" : $"{_days} dias")}";

    private async Task SearchAsync(bool more = false)
    {
        if (_busy) return;
        int? next = more ? SvnView.NextLimit(_limit) : SvnQuery.DefaultLimit;
        if (next is not { } limit) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _busy = true;

        var text = more ? _lastText : _query.Text.Trim();
        var days = _days;
        var from = _from; var until = _until;
        var dirs = _dirs?.ToList();
        if (!more) { _lastText = text; _lastSpec = SearchSpec.Parse(text); _lastPeriodText = PeriodDescription(); }
        var spec = _lastSpec;
        _progressTotal = 0;
        _search.IsEnabled = false;
        _cancel.Visibility = Visibility.Visible;
        _progress.Visibility = Visibility.Visible;
        _limitBanner.Visibility = _problemBanner.Visibility = Visibility.Collapsed;
        _grid.ItemsSource = null;
        _rows = new();
        _view = null;
        _versionFilter = _authorFilter = _kindFilter = null;
        _bucket = null;
        _filter.Clear();
        _emptyPanel.Visibility = Visibility.Collapsed;
        _summaryBox.Visibility = Visibility.Collapsed;
        _startedAt = DateTime.Now;
        _clock.Start();
        UpdateElapsed();
        try
        {
            var progress = new Progress<(int Done, int Total, string Dir)>(p => { _progressIndex = p.Done; _progressTotal = p.Total; _progressDir = p.Dir; UpdateElapsed(); });
            var result = await SvnQuery.RunAsync(new SvnClient(_settings.SvnExecutable), _settings, spec.ServerText ?? "", days, limit, ct, dirs, from, until,
                spec.RevFrom, spec.RevTo, progress);
            _limit = limit;
            _hasSearched = true;
            ApplyMore();
            var monitored = _monitorEntries is null ? result.Rows : SvnView.WithMonitor(result.Rows, _monitorEntries());
            _rows = monitored.Where(r => ConsultaView.Matches(r, spec)).ToList();   // autor:, versão:, arquivo:, msg:, rev:
            ShowResult(text, result);
            RememberSearch(text);
            AppLog.Info($"Consulta SVN: '{text}' ({_lastPeriodText}, limite {limit}) -> {result.Rows.Count} commit(s), {result.Problems.Count} problema(s).");
        }
        catch (OperationCanceledException)
        {
            if (IsLoaded) { ShowEmpty("Consulta cancelada."); SetStatus("Consulta cancelada."); }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Xml.XmlException)
        {
            AppLog.Warn("Consulta SVN falhou.", ex);
            ShowEmpty("Não foi possível consultar o SVN:\n" + ex.Message, retry: true);
            SetStatus("Não foi possível consultar o SVN: " + ex.Message);
        }
        finally
        {
            _clock.Stop();
            _busy = false;
            _search.IsEnabled = true;
            _cancel.Visibility = Visibility.Collapsed;
            _progress.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowResult(string text, SvnQueryResult result)
    {
        var rows = _rows;
        if (result.Problems.Count > 0)
        {
            _problemText.Text = "Falhou em: " + string.Join(" | ", result.Problems);
            _problemBanner.Visibility = Visibility.Visible;
        }
        var next = SvnView.NextLimit(_limit);
        if (result.Rows.Count >= _limit)
        {
            _limitText.Text = next is null
                ? $"Mostrando só os {_limit:N0} commits mais novos. Afine a busca (texto mais específico ou período menor) para ver os outros."
                : $"Mostrando só os {_limit:N0} commits mais novos. Carregue mais ou afine a busca (texto mais específico ou período menor).";
            _loadMore.Visibility = next is null ? Visibility.Collapsed : Visibility.Visible;
            _loadMore.Content = next is { } n ? $"Carregar mais ({n:N0})" : "Carregar mais";
            _limitBanner.Visibility = Visibility.Visible;
        }
        if (rows.Count == 0)
        {
            _summaryBox.Visibility = Visibility.Collapsed;
            ShowEmpty(_lastSpec.RevFrom is { } a && _lastSpec.RevTo is { } b
                    ? (a == b ? $"A revisão {a} não alterou nenhum dos diretórios monitorados." : $"Nenhum commit nas revisões {a} a {b}.")
                : SvnQuery.TryParseRevision(text, out var r) ? $"A revisão {r} não alterou nenhum dos diretórios monitorados."
                : _lastSpec.HasOperators ? $"Nenhum commit encontrado {_lastPeriodText} com {string.Join(", ", _lastSpec.Tokens.Select(t => t.Label))}.\nTente tirar algum filtro (clique no ✕ do chip)."
                : $"Nenhum commit encontrado {_lastPeriodText}.\nTente um período maior ou outro texto.");
            SetStatus(result.Problems.Count > 0 ? "A consulta falhou em algum diretório." : "Nenhum commit encontrado.");
            return;
        }
        _emptyPanel.Visibility = Visibility.Collapsed;
        BuildChips(rows);
        BuildAuthors(rows);
        BuildActivity(rows);
        BuildStatusChips(rows);
        BuildHighlights(rows);
        _view = new ListCollectionView(_rows) { Filter = Passes };
        ApplyGrouping();
        ApplySort();
        _grid.ItemsSource = _view;
        _kindFilter = _pendingKind;
        _pendingKind = null;
        ApplyView();
        _grid.SelectedIndex = 0;
        SetStatus($"Consultado às {DateTime.Now:HH:mm} em {(int)(DateTime.Now - _startedAt).TotalSeconds} s.");
    }

    // ------------------------------------------------------------ filtros sobre o resultado

    private bool Passes(object o)
    {
        if (o is not SvnCommitRow r) return false;
        if (_versionFilter is { } v && !r.VersionList.Contains(v)) return false;
        if (_authorFilter is { } a && !string.Equals(r.Author, a, StringComparison.OrdinalIgnoreCase)) return false;
        if (_kindFilter is { } k && r.MonitorKind != k) return false;
        if (_bucket is { } b && (r.Timestamp.Date < b.Start || r.Timestamp.Date > b.End)) return false;
        return SvnView.Matches(r, _filter.Text);
    }

    private bool AnyFilter => _versionFilter is not null || _authorFilter is not null || _kindFilter is not null || _bucket is not null || _filter.Text.Trim().Length > 0;

    private void ClearFilters()
    {
        _versionFilter = _authorFilter = _kindFilter = null;
        _bucket = null;
        _filter.Clear();
        _loadingAuthors = true;
        if (_authors.Items.Count > 0) _authors.SelectedIndex = 0;
        _loadingAuthors = false;
        ApplyView();
    }

    private void BuildChips(List<SvnCommitRow> rows)
    {
        _chips.Children.Clear();
        var counts = SvnQuery.VersionCounts(rows);
        foreach (var (version, count) in counts.Take(10))
        {
            var v = version;
            var chip = new Button { Content = $"{version} · {count}", Height = 28, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 4), FontSize = 12.5,
                ToolTip = "Mostrar só os commits desta versão (clique de novo para ver todos)" };
            System.Windows.Automation.AutomationProperties.SetName(chip, $"Filtrar versão {version}: {count} commits");
            chip.Click += (_, _) => { _versionFilter = _versionFilter == v ? null : v; ApplyView(); };
            chip.Tag = v;
            _chips.Children.Add(chip);
        }
        if (counts.Count > 10)
        {
            var more = new TextBlock { Text = $"+{counts.Count - 10} versões", VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5, Margin = new Thickness(2, 0, 0, 4) };
            more.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            _chips.Children.Add(more);
        }
        _summaryBox.Visibility = Visibility.Visible;
    }

    private void BuildAuthors(List<SvnCommitRow> rows)
    {
        _loadingAuthors = true;
        _authors.Items.Clear();
        var authors = SvnView.AuthorCounts(rows);
        _authors.Items.Add(new ComboBoxItem { Content = $"Todos os autores ({authors.Count})", Tag = null });
        foreach (var (author, count) in authors)
            _authors.Items.Add(new ComboBoxItem { Content = $"{author} · {count}", Tag = author });
        _authors.SelectedIndex = 0;
        _authors.Visibility = authors.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _loadingAuthors = false;
    }

    private void BuildActivity(List<SvnCommitRow> rows)
    {
        _activity.Children.Clear();
        _activity.ColumnDefinitions.Clear();
        var buckets = SvnView.Activity(rows);
        _activity.Visibility = buckets.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
        if (buckets.Count < 2) return;
        var max = Math.Max(1, buckets.Max(b => b.Count));
        var weekly = buckets[0].Start != buckets[0].End;
        for (var i = 0; i < buckets.Count; i++)
        {
            var b = buckets[i];
            _activity.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var bar = new Border { VerticalAlignment = VerticalAlignment.Bottom, Height = b.Count == 0 ? 1 : Math.Max(3, 38.0 * b.Count / max),
                CornerRadius = new CornerRadius(2, 2, 0, 0), Margin = new Thickness(1, 0, 1, 0) };
            var cell = new Border { Background = System.Windows.Media.Brushes.Transparent, Cursor = Cursors.Hand, Tag = b, Child = bar,
                ToolTip = $"{b.Label}: {b.Count} commit{(b.Count == 1 ? "" : "s")}{(weekly ? " na semana" : "")}\nClique para ver só estes commits." };
            System.Windows.Automation.AutomationProperties.SetName(cell, $"{b.Label}: {b.Count} commits");
            cell.MouseLeftButtonUp += (_, _) => { _bucket = _bucket == b ? null : b; ApplyView(); };
            Grid.SetColumn(cell, i);
            _activity.Children.Add(cell);
        }
        RefreshActivity();
    }

    private void RefreshActivity()
    {
        var today = DateTime.Today;
        foreach (var cell in _activity.Children.OfType<Border>())
        {
            if (cell.Tag is not ActivityBucket b || cell.Child is not Border bar) continue;
            var selected = _bucket == b;
            var current = today >= b.Start && today <= b.End;
            bar.SetResourceReference(Border.BackgroundProperty, b.Count == 0 ? "BorderStrongBrush" : current ? "SuccessBrush" : "PrimaryBrush");
            bar.Opacity = _bucket is null || selected ? 1.0 : 0.35;
            cell.SetResourceReference(Border.BackgroundProperty, selected ? "PrimarySoftBrush" : "SurfaceBrush");
            if (!selected) cell.Background = System.Windows.Media.Brushes.Transparent;
        }
    }

    private void ApplyView()
    {
        if (_view is null) return;
        _view.Refresh();
        var shown = _view.Count;
        var parts = new List<string>();
        if (_versionFilter is not null) parts.Add($"versão {_versionFilter}");
        if (_authorFilter is not null) parts.Add(_authorFilter);
        if (_kindFilter is not null) parts.Add("monitor: " + ConsultaView.KindLabel(_kindFilter));
        if (_bucket is { } b) parts.Add(b.Label);
        if (_filter.Text.Trim().Length > 0) parts.Add($"“{_filter.Text.Trim()}”");
        _summary.Text = !AnyFilter
            ? $"{_rows.Count:N0} commit{(_rows.Count == 1 ? "" : "s")}"
            : $"{shown:N0} de {_rows.Count:N0} commits · {string.Join(" · ", parts)}";
        _clearFilters.Visibility = AnyFilter ? Visibility.Visible : Visibility.Collapsed;
        foreach (var c in _chips.Children.OfType<Button>())
        {
            Mark(c, (string?)c.Tag == _versionFilter);
        }
        foreach (var c in _statusChips.Children.OfType<Button>())
        {
            if (c.Tag is not string kind) continue;
            Mark(c, kind == _kindFilter);
        }
        var current = _view.Cast<SvnCommitRow>().ToList();
        _headline.Text = ConsultaView.Headline(current);
        _headline.Visibility = _headline.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshActivity();
        if (shown == 0 && _rows.Count > 0) { ShowEmpty("Nenhum commit combina com os filtros."); _emptyClear.Visibility = Visibility.Visible; }
        else if (_rows.Count > 0) _emptyPanel.Visibility = Visibility.Collapsed;
        if (_grid.SelectedItem is null && shown > 0) _grid.SelectedIndex = 0;
    }

    // ------------------------------------------------------------ detalhe

    private IReadOnlyList<SvnCommitRow> Selected => _grid.SelectedItems.OfType<SvnCommitRow>().ToList();
    private SvnCommitRow? Current => Selected.Count == 1 ? Selected[0] : null;

    private void OnSelected()
    {
        var sel = Selected;
        var row = Current;
        _copy.IsEnabled = sel.Count > 0;
        _copy.ToolTip = sel.Count == 0 ? "Selecione um commit na tabela" : "Copiar a revisão, a mensagem, a linha de chat ou a lista de arquivos";
        _diff.IsEnabled = row is not null;
        _jenkins.IsEnabled = row is { VersionList.Count: > 0 };
        var inMonitor = row is { MonitorKind: not ("" or "none") } && _goToMonitor is not null;
        _goMonitor.IsEnabled = inMonitor;
        _goMonitor.Visibility = _goToMonitor is null ? Visibility.Collapsed : Visibility.Visible;
        _goMonitor.ToolTip = row is null ? "Selecione um commit na tabela"
            : inMonitor ? "Seleciona esta revisão na lista principal do monitor" : "Este commit não está na lista do monitor";
        _jenkins.ToolTip = row is null ? "Selecione um commit na tabela"
            : row.VersionList.Count == 0 ? "Este commit não está numa versão reconhecida" : "Abre a página do job da versão no Jenkins";
        _diff.ToolTip = row is null ? "Selecione um commit na tabela" : "Mostra o que este commit mudou (svn diff), só para leitura. Duplo clique na linha faz o mesmo.";
        var older = row is null ? null : ConsultaView.Neighbor(_rows, row, older: true);
        var newer = row is null ? null : ConsultaView.Neighbor(_rows, row, older: false);
        _prev.IsEnabled = older is not null;
        _next.IsEnabled = newer is not null;
        _prev.ToolTip = older is not null ? $"Vai para a r{older.Revision}, o commit anterior desta versão (Alt+←)" : row is null ? "Selecione um commit na tabela" : "Não há commit anterior desta versão neste resultado";
        _next.ToolTip = newer is not null ? $"Vai para a r{newer.Revision}, o próximo commit desta versão (Alt+→)" : row is null ? "Selecione um commit na tabela" : "Não há commit mais novo desta versão neste resultado";
        _range.IsEnabled = sel.Count == 2;
        _range.Visibility = sel.Count == 2 ? Visibility.Visible : Visibility.Collapsed;
        _range.ToolTip = sel.Count == 2 ? "Mostra tudo o que mudou depois do commit mais antigo até o mais novo, inclusive (svn diff, só leitura)" : "Selecione 2 commits (Ctrl+clique) para ver o que mudou entre eles";
        _allFiles = new();
        if (sel.Count > 1)
        {
            _detailTitle.Text = $"{sel.Count:N0} commits selecionados";
            _detailMeta.Text = "r" + string.Join(", r", sel.Take(8).Select(r => r.Revision)) + (sel.Count > 8 ? $" … (+{sel.Count - 8})" : "");
            _message.Text = SvnView.RowsText(sel);
            _filesLabel.Text = "Arquivos alterados";
            _filesSummary.Text = "";
            ShowFiles("Selecione um só commit para ver os arquivos dele.");
            return;
        }
        if (row is null)
        {
            _detailTitle.Text = "Selecione um commit";
            _detailMeta.Text = "";
            _message.Text = "";
            _filesLabel.Text = "Arquivos alterados";
            _filesSummary.Text = "";
            ShowFiles("");
            return;
        }
        _detailTitle.Text = $"r{row.Revision} · {row.MessageFirstLine}";
        _detailMeta.Text = $"{row.Author} · {row.TimestampText}" + (row.Versions.Length > 0 ? $" · {row.Versions}" : " · sem versão reconhecida")
            + (row.MonitorText.Length > 0 ? $" · monitor: {row.MonitorText}" : "");
        _message.Text = row.Message;
        _allFiles = SvnView.ParseFiles(row.Paths);
        var n = _allFiles.Count;
        _filesLabel.Text = n > 0 ? $"Arquivos alterados ({n:N0})" : "Arquivos alterados";
        _filesSummary.Text = SvnView.FilesSummary(_allFiles);
        ShowFiles(n > 0 ? null : "A consulta não trouxe a lista de arquivos deste commit.");
    }

    /// <summary>Mostra a lista de arquivos do commit (filtrada pela busca) ou, no lugar dela, uma nota.</summary>
    private void ShowFiles(string? note = null)
    {
        _filesNote.Text = note ?? "";
        _filesNote.Visibility = string.IsNullOrEmpty(note) ? Visibility.Collapsed : Visibility.Visible;
        var shown = SvnView.FilterFiles(_allFiles, _fileSearch.Text);
        if (_byFolder.IsChecked == true && shown.Count > 0)
        {
            var cv = new ListCollectionView(shown);
            cv.GroupDescriptions.Add(new PropertyGroupDescription(nameof(FileChange.Folder)));
            _fileList.ItemsSource = cv;
        }
        else _fileList.ItemsSource = shown;
        _fileList.Visibility = string.IsNullOrEmpty(note) ? Visibility.Visible : Visibility.Hidden;
        _fileSearch.IsEnabled = _allFiles.Count > 0;
        if (string.IsNullOrEmpty(note) && shown.Count == 0 && _allFiles.Count > 0)
        {
            _filesNote.Text = "Nenhum arquivo com esse texto.";
            _filesNote.Visibility = Visibility.Visible;
        }
    }

    // ------------------------------------------------------------ acoes (so leitura / area de transferencia)

    private void CopyText(string text, string done)
    {
        try
        {
            Clipboard.SetText(text);
            SetStatus(done);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            SetStatus("Não foi possível acessar a área de transferência. Tente de novo.");
        }
    }

    private void ShowCopyMenu()
    {
        var sel = Selected;
        if (sel.Count == 0) return;
        var menu = new ContextMenu { PlacementTarget = _copy, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        MenuItem Item(string header, Action act, bool enabled = true)
        {
            var i = new MenuItem { Header = header, IsEnabled = enabled };
            i.Click += (_, _) => act();
            return i;
        }
        var shownFiles = SvnView.FilterFiles(_allFiles, _fileSearch.Text).Count;
        menu.Items.Add(Item(sel.Count > 1 ? "Copiar revisões (Ctrl+C)" : "Copiar revisão (Ctrl+C)", CopyRevision));
        menu.Items.Add(Item("Copiar mensagem", CopyMessage, Current is not null));
        menu.Items.Add(Item(sel.Count > 1 ? "Copiar linhas de chat" : "Copiar linha de chat", CopyChat));
        menu.Items.Add(Item("Copiar arquivos do commit", CopyFiles, Current is not null && shownFiles > 0));
        menu.IsOpen = true;
    }

    /// <summary>"Ver no monitor" e "Abrir no Jenkins"; os botoes (fora da tela) guardam o estado e o motivo.</summary>
    private void ShowDetailMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _detailMore, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        void Add(Button source, string header, Action act)
        {
            if (source.Visibility != Visibility.Visible) return;
            var item = new MenuItem { Header = header, IsEnabled = source.IsEnabled, ToolTip = source.ToolTip };
            ToolTipService.SetShowOnDisabled(item, true);
            item.Click += (_, _) => Dispatcher.BeginInvoke(act);
            menu.Items.Add(item);
        }
        Add(_goMonitor, "Ver no monitor", GoToMonitor);
        Add(_jenkins, "Abrir no Jenkins…", OpenJenkins);
        menu.IsOpen = true;
    }

    private void ApplyMore()
    {
        _more.Content = s_moreOpen ? "Menos filtros ▴" : "Mais filtros ▾";
        _moreResults.Visibility = s_moreOpen ? Visibility.Visible : Visibility.Collapsed;
        // antes da primeira consulta os atalhos e as buscas recentes ficam a vista: sao o jeito mais rapido de comecar
        _shortcutsBox.Visibility = s_moreOpen || !_hasSearched ? Visibility.Visible : Visibility.Collapsed;
    }

    private void CopyRevision()
    {
        var sel = Selected;
        if (sel.Count == 0) return;
        CopyText(SvnView.RevisionsText(sel), sel.Count == 1 ? $"Revisão {sel[0].Revision} copiada." : $"{sel.Count} revisões copiadas.");
    }

    private void CopyMessage()
    {
        if (Current is not { } row) return;
        CopyText(row.Message, $"Mensagem da revisão {row.Revision} copiada.");
    }

    private void CopyFiles()
    {
        var shown = SvnView.FilterFiles(_allFiles, _fileSearch.Text);
        if (shown.Count == 0) return;
        CopyText(string.Join(Environment.NewLine, shown.Select(f => f.Path)), $"{shown.Count:N0} arquivo{(shown.Count == 1 ? "" : "s")} copiado{(shown.Count == 1 ? "" : "s")}.");
    }

    private void OpenDiff()
    {
        if (Current is not { } row) return;
        new DiffWindow(this, _settings, row).Show();
    }

    private void GoToMonitor()
    {
        if (Current is not { } row || _goToMonitor is null) return;
        var message = _goToMonitor(row.Revision.ToString());
        SetStatus(message ?? $"A revisão {row.Revision} foi selecionada na lista do monitor.");
    }

    // ------------------------------------------------------------ busca: operadores, atalhos e favoritos

    /// <summary>Os operadores digitados viram chips ("autor: felipe ✕"); o ✕ tira o operador do campo e consulta de novo.</summary>
    private void RebuildSpecChips()
    {
        var spec = SearchSpec.Parse(_query.Text);
        _specRow.Children.Clear();
        _specRow.Visibility = spec.HasOperators ? Visibility.Visible : Visibility.Collapsed;
        if (!spec.HasOperators) return;
        var lbl = new TextBlock { Text = "Entendi", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 4) };
        lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _specRow.Children.Add(lbl);
        foreach (var t in spec.Tokens)
        {
            var token = t;
            var chip = new Button { Content = token.Label + "  ✕", Height = 28, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 4),
                ToolTip = "Tirar este filtro da busca" };
            chip.SetResourceReference(BackgroundProperty, "PrimarySoftBrush");
            chip.SetResourceReference(BorderBrushProperty, "PrimaryBrush");
            System.Windows.Automation.AutomationProperties.SetName(chip, "Tirar o filtro " + token.Label);
            chip.Click += async (_, _) =>
            {
                _query.Text = SearchSpec.Without(_query.Text, token);
                if (_hasSearched && !_busy) await SearchAsync();
            };
            _specRow.Children.Add(chip);
        }
    }

    private void RebuildQuick()
    {
        _quickRow.Children.Clear();
        var lbl = new TextBlock { Text = "Atalhos", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 4) };
        lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _quickRow.Children.Add(lbl);
        Button Add(string text, string tip, Func<Task> act, string? name = null)
        {
            var b = new Button { Content = text, Height = 28, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 4), ToolTip = tip };
            System.Windows.Automation.AutomationProperties.SetName(b, name ?? text);
            b.Click += async (_, _) => { if (!_busy) await act(); };
            _quickRow.Children.Add(b);
            return b;
        }
        Add("Hoje", "Os commits de hoje (com o texto do campo, se houver)", TodayAsync);
        var mine = Add("Meus commits", _prefs.Me.Length > 0 ? $"Seus commits ({_prefs.Me}). Botão direito: trocar o usuário." : "Pergunta seu usuário do SVN uma vez e procura os seus commits", MineAsync);
        var meMenu = new ContextMenu();
        var change = new MenuItem { Header = "Trocar o usuário do SVN…" };
        change.Click += (_, _) => { if (AskMe()) RebuildQuick(); };
        meMenu.Items.Add(change);
        mine.ContextMenu = meMenu;
        if (_monitorEntries is not null) Add("Com erro no monitor", "Mostra só os commits que deram erro na lista do monitor", ErrorsAsync);
        Add("☆ Salvar busca", "Guarda a busca do campo nos favoritos (arquivo " + ConsultaView.PrefsFile + " na pasta de dados do app)", () => { SaveFavorite(); return Task.CompletedTask; }, "Salvar a busca nos favoritos");
        foreach (var f in _prefs.Favorites)
        {
            var text = f;
            var fav = Add("★ " + (f.Length > 26 ? f[..25] + "…" : f), $"Consultar: {f}\nBotão direito: remover dos favoritos", () => { _query.Text = text; return SearchAsync(); }, "Favorito " + f);
            var menu = new ContextMenu();
            var remove = new MenuItem { Header = "Remover dos favoritos" };
            remove.Click += (_, _) =>
            {
                _prefs.Favorites.RemoveAll(x => x == text);
                if (!ConsultaView.SavePrefs(_dataFolder, _prefs)) SetStatus("Não foi possível gravar os favoritos.");
                RebuildQuick();
            };
            menu.Items.Add(remove);
            fav.ContextMenu = menu;
        }
    }

    private async Task TodayAsync()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        _from = _until = today;
        UpdatePeriodButtons();
        await SearchAsync();
    }

    private bool AskMe()
    {
        var name = InputDialog.Prompt(this, "Meus commits", "Seu usuário no SVN (como aparece na coluna Autor, ex.: felipe.santos):", _prefs.Me);
        if (string.IsNullOrWhiteSpace(name)) return false;
        _prefs.Me = name.Trim();
        if (!ConsultaView.SavePrefs(_dataFolder, _prefs)) SetStatus("Não foi possível gravar o usuário; vale só até fechar o app.");
        return true;
    }

    private async Task MineAsync()
    {
        if (_prefs.Me.Length == 0 && !AskMe()) return;
        RebuildQuick();
        _query.Text = SearchSpec.With(_query.Text, "autor", _prefs.Me);
        await SearchAsync();
    }

    private async Task ErrorsAsync()
    {
        if (_hasSearched && _rows.Count > 0 && _view is not null)
        {
            _kindFilter = _kindFilter == "err" ? null : "err";
            ApplyView();
            return;
        }
        _pendingKind = "err";
        await SearchAsync();
    }

    private void SaveFavorite()
    {
        var text = _query.Text.Trim();
        if (text.Length == 0) { SetStatus("Digite uma busca no campo para salvar nos favoritos."); return; }
        ConsultaView.AddFavorite(_prefs, text);
        SetStatus(ConsultaView.SavePrefs(_dataFolder, _prefs) ? $"Busca salva nos favoritos: {text}" : "Favorito só até fechar o app: não foi possível gravar na pasta de dados.");
        RebuildQuick();
    }

    private bool TryPasteRevision()
    {
        try
        {
            if (!Clipboard.ContainsText()) return false;
            var text = Clipboard.GetText().Trim();
            if (!SvnQuery.TryParseRevision(text, out _)) return false;
            _query.Text = text;
            return true;
        }
        catch (System.Runtime.InteropServices.COMException) { return false; }
    }

    // ------------------------------------------------------------ resumo: situacao no monitor e pontos de atencao

    private void BuildStatusChips(List<SvnCommitRow> rows)
    {
        _statusChips.Children.Clear();
        var counts = ConsultaView.StatusCounts(rows);
        if (counts.Count == 0) return;
        var lbl = new TextBlock { Text = "No monitor", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 4) };
        lbl.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _statusChips.Children.Add(lbl);
        foreach (var c in counts)
        {
            var kind = c.Kind;
            var chip = new Button { Content = $"{c.Label} · {c.Count}", Tag = kind, Height = 28, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 4),
                ToolTip = "Mostrar só os commits nesta situação (clique de novo para ver todos)" };
            System.Windows.Automation.AutomationProperties.SetName(chip, $"Filtrar situação no monitor {c.Label}: {c.Count} commits");
            chip.Click += (_, _) => { _kindFilter = _kindFilter == kind ? null : kind; ApplyView(); };
            _statusChips.Children.Add(chip);
        }
    }

    private void BuildHighlights(List<SvnCommitRow> rows)
    {
        _highlights.Children.Clear();
        foreach (var h in ConsultaView.Highlights(rows))
        {
            var item = h;
            var b = new Button { Content = h.Text, Height = 28, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 4), ToolTip = "Clique para filtrar por isto" };
            System.Windows.Automation.AutomationProperties.SetName(b, "Ponto de atenção: " + h.Text);
            b.Click += (_, _) =>
            {
                switch (item.Type)
                {
                    case "author": _authorFilter = item.Value; SyncAuthors(item.Value); break;
                    case "version": _versionFilter = item.Value; break;
                    case "kind": _kindFilter = item.Value; break;
                }
                ApplyView();
            };
            _highlights.Children.Add(b);
        }
        _highlights.Visibility = _highlights.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SyncAuthors(string? author)
    {
        _loadingAuthors = true;
        foreach (var i in _authors.Items.OfType<ComboBoxItem>().Where(i => Equals(i.Tag, author))) _authors.SelectedItem = i;
        _loadingAuthors = false;
    }

    // ------------------------------------------------------------ tabela: grupos, ordem e detalhe

    private void ApplyGrouping()
    {
        if (_view is null) return;
        _view.GroupDescriptions.Clear();
        if (s_group == 1) _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SvnCommitRow.DayText)));
        else if (s_group == 2) _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(SvnCommitRow.FirstVersion)));
    }

    private void ApplySort()
    {
        if (_view is null || s_sort is not { } sort) return;
        _view.SortDescriptions.Clear();
        _view.SortDescriptions.Add(new SortDescription(sort.Path, sort.Direction));
        foreach (var c in _grid.Columns) c.SortDirection = c.SortMemberPath == sort.Path ? sort.Direction : null;
    }

    private static GroupStyle BuildGroupStyle()
    {
        var exp = new FrameworkElementFactory(typeof(Expander));
        exp.SetBinding(HeaderedContentControl.HeaderProperty, new Binding());
        exp.SetValue(Expander.IsExpandedProperty, true);
        exp.SetValue(HeaderedContentControl.HeaderTemplateProperty, Template(
            @"<TextBlock FontWeight=""SemiBold"" Foreground=""{DynamicResource TextMutedBrush}"" VerticalAlignment=""Center"" Margin=""4,2""><Run Text=""{Binding Name, Mode=OneWay}""/><Run Text="" · ""/><Run Text=""{Binding ItemCount, Mode=OneWay}""/><Run Text="" commits""/></TextBlock>"));
        exp.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
        var style = new Style(typeof(GroupItem));
        style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(GroupItem)) { VisualTree = exp }));
        return new GroupStyle { ContainerStyle = style };
    }

    private static DataTemplate Template(string inner) =>
        (DataTemplate)XamlReader.Parse(
            @"<DataTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"" xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"">" + inner + "</DataTemplate>");

    private void ToggleDetail()
    {
        s_detailOpen = !s_detailOpen;
        ApplyDetailOpen();
    }

    private void ApplyDetailOpen()
    {
        var open = s_detailOpen;
        if (_detailBox is not null) _detailBox.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _splitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _detailRow.MinHeight = open ? 170 : 0;
        _detailRow.Height = open ? new GridLength(2, GridUnitType.Star) : GridLength.Auto;
        _detailToggle.Content = open ? "▾ Esconder detalhe" : "▸ Mostrar detalhe";
        _detailToggle.ToolTip = "Esconde ou mostra o painel com a mensagem e os arquivos do commit (Ctrl+D)";
    }

    private void SelectRow(SvnCommitRow row)
    {
        if (_view is null) return;
        if (!_view.Contains(row)) ClearFilters();
        _grid.SelectedItem = row;
        _grid.ScrollIntoView(row);
    }

    private void GoNeighbor(bool older)
    {
        if (Current is not { } row) return;
        var target = ConsultaView.Neighbor(_rows, row, older);
        if (target is null) { SetStatus(older ? "Não há commit anterior desta versão neste resultado." : "Não há commit mais novo desta versão neste resultado."); return; }
        SelectRow(target);
        SetStatus($"r{target.Revision}: {(older ? "anterior" : "próximo")} da versão {target.Versions}.");
    }

    private void CopyChat()
    {
        var sel = Selected;
        if (sel.Count == 0) return;
        CopyText(ConsultaView.ChatText(sel), sel.Count == 1 ? "Linha de chat copiada." : $"{sel.Count} linhas de chat copiadas.");
    }

    private void OpenFileDiff()
    {
        if (Current is not { } row || _fileList.SelectedItem is not FileChange file) return;
        DiffWindow.ForFile(this, _settings, row, file).Show();
    }

    private void OpenRangeDiff()
    {
        var sel = Selected;
        if (sel.Count != 2) return;
        DiffWindow.ForRange(this, _settings, sel[0], sel[1]).Show();
    }

    private IReadOnlyList<SvnCommitRow> ExportRows()
    {
        var sel = Selected;
        return sel.Count > 1 ? sel : (_view?.Cast<SvnCommitRow>().ToList() ?? new List<SvnCommitRow>());
    }

    private void ShowExportMenu()
    {
        var rows = ExportRows();
        var what = Selected.Count > 1 ? $"{rows.Count:N0} selecionados" : $"{rows.Count:N0} mostrados";
        var menu = new ContextMenu { PlacementTarget = _export, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        MenuItem Item(string header, Action act)
        {
            var i = new MenuItem { Header = header, IsEnabled = rows.Count > 0 };
            i.Click += (_, _) => act();
            return i;
        }
        menu.Items.Add(Item($"Copiar revisões ({what})", () => CopyText(SvnView.RevisionsText(rows), $"{rows.Count:N0} revisões copiadas.")));
        menu.Items.Add(Item($"Copiar linhas ({what})", () => CopyText(SvnView.RowsText(rows), $"{rows.Count:N0} commits copiados.")));
        menu.Items.Add(Item($"Copiar como linhas de chat ({what})", () => CopyText(ConsultaView.ChatText(rows), $"{rows.Count:N0} linhas de chat copiadas.")));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item($"Exportar CSV… ({what})", () => ExportCsv(rows)));
        menu.IsOpen = true;
    }

    private void ExportCsv(IReadOnlyList<SvnCommitRow> rows)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Exportar commits",
            Filter = "CSV (*.csv)|*.csv",
            FileName = $"MonitorSVN-consulta-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            DefaultExt = ".csv",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            CsvExporter.Save(dialog.FileName, SvnView.ToCsv(rows));
            AppLog.Info($"Consulta SVN exportada: {dialog.FileName} ({rows.Count} commits).");
            SetStatus($"{rows.Count:N0} commits exportados para {dialog.FileName}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Não exportou a consulta SVN.", ex);
            SetStatus("Não foi possível salvar o arquivo: " + ex.Message);
        }
    }

    /// <summary>Abre a pagina do job da versao no Jenkins; com mais de uma versao no commit, abre um menu para escolher.</summary>
    private void OpenJenkins()
    {
        if (Current is not { VersionList: { Count: > 0 } versions }) return;
        if (versions.Count == 1) { OpenVersion(versions[0]); return; }
        var menu = new ContextMenu { PlacementTarget = _detailMore, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var v in versions)
        {
            var version = v;
            var item = new MenuItem { Header = $"Abrir {v}" };
            item.Click += (_, _) => OpenVersion(version);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void OpenVersion(string version)
    {
        var url = JenkinsClient.BuildUrl(_settings.JenkinsUrl, version, null);
        if (url is null) { SetStatus("A URL raiz do Jenkins não é um endereço http/https válido. Confira na aba Configurações."); return; }
        try
        {
            Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
            AppLog.Info($"Aberto no navegador: {url.AbsoluteUri}");
            SetStatus($"Aberto no navegador: {version}.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppLog.Warn($"Nao foi possivel abrir {url.AbsoluteUri} no navegador.", ex);
            SetStatus("Não foi possível abrir o navegador: " + ex.Message);
        }
    }
}
