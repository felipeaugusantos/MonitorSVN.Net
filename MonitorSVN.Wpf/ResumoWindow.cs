using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using MonitorSVN.Models;
using MonitorSVN.Services;
using static MonitorSVN.LibDialogKit;

namespace MonitorSVN;

/// <summary>
/// Resumo gerencial do historico: indicadores (com comparacao e detalhe ao clicar), commits por dia, tabelas por dia e por
/// autor e a secao Releases. Tudo com as cores do tema (claro/escuro); a cor nunca e a unica informacao (ha sempre texto e numero).
/// Somente leitura: so lê o historico em memoria; o unico arquivo gravado e o CSV que o usuario escolhe exportar.
/// </summary>
public sealed class ResumoWindow : Window
{
    private static readonly (string Text, int Days)[] Periods =
        { ("Hoje", 1), ("7 dias", 7), ("30 dias", 30), ("90 dias", 90) };
    private const int CustomIndex = 4;

    private const double ChartHeight = 96;

    private readonly IEnumerable<LogEntry> _entries;
    private readonly Func<CancellationToken, Task<IReadOnlyList<string>>>? _listJobs;
    private readonly string? _jenkinsUrl;
    private readonly CancellationTokenSource _cts = new();
    private IReadOnlyList<string>? _jobs;
    private bool _jobsLoaded;
    private bool _jobsFailed;
    private bool _loadingJobs;
    private static int s_period = 1;   // periodo escolhido, lembrado so enquanto o app esta aberto
    private int _selected = s_period;
    private DateTime _customFrom = DateTime.Today.AddDays(-6);
    private DateTime _customTo = DateTime.Today;
    private Summary _summary = null!;
    private int _chartMode;   // 0 = commits, 1 = so erros
    private SummaryGroup? _detailGroup;
    private IReadOnlyList<ReleaseRow> _allReleases = Array.Empty<ReleaseRow>();
    private SummaryExtras.ReleaseFilter _releaseFilter = SummaryExtras.ReleaseFilter.All;

    private readonly TextBlock _headline = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _attention = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly List<System.Windows.Shapes.Polyline> _sparks = new();
    private readonly List<TextBlock> _valueBlocks = new();
    private readonly CheckBox _compare = new() { Content = "Comparar com o período anterior", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), ToolTip = "Mostra, tracejado, o mesmo número de dias logo antes deste período" };
    private readonly CheckBox _onlyErrAuthors = new() { Content = "Só com erro", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Canvas _overlay = new() { Height = ChartHeight, IsHitTestVisible = false };
    private (string Title, List<LogEntry> Rows)? _detailCustom;
    private readonly List<string> _recentExports = new();
    private ContextMenu _exportMenu = null!;
    private Grid _twoGrid = null!;
    private Border _dayCardRef = null!, _authorCardRef = null!;
    private bool _stacked;
    private bool _prevAvailable;
    private string _jobsError = "";
    private int[] _curSeries = [], _prevSeries = [];
    private readonly List<Button> _periodButtons = new();
    private readonly Button _customButton = new() { Content = "Escolher…", MinWidth = 86, Height = 32, Margin = new Thickness(0, 0, 8, 0), ToolTip = "Escolher um intervalo de datas (até 90 dias) — tecla 5" };
    private readonly TextBlock _periodText = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 };
    private readonly (string Label, string Accent, SummaryGroup? Group)[] _cardSpecs =
    {
        ("Commits", "NeutralBrush", SummaryGroup.Commits), ("Gerados", "SuccessBrush", SummaryGroup.Generated), ("Erros", "DangerBrush", SummaryGroup.Errors),
        ("Em andamento", "PrimaryBrush", SummaryGroup.InProgress), ("Tempo de geração", "NeutralBrush", null), ("Commit até pronto", "NeutralBrush", null)
    };
    private readonly List<(TextBlock Value, TextBlock Sub, TextBlock Delta, Border Card)> _cards = new();

    private readonly StackPanel _content = new();
    private readonly TextBlock _empty = new()
    {
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 24, 0, 8), Visibility = Visibility.Collapsed,
        Text = "Nenhum commit registrado neste período.\n\nO histórico é gravado neste computador, a cada verificação " +
               "do app. Em uma máquina nova ou recém-instalada ele começa vazio e vai enchendo com o uso."
    };
    private readonly StackPanel _chartSection = new();
    private readonly System.Windows.Controls.Primitives.UniformGrid _chart = new() { Rows = 1, Height = ChartHeight };
    private readonly Grid _chartAxis = new() { Margin = new Thickness(30, 4, 0, 0) };
    private readonly TextBlock _maxLabel = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, -2, 4, 0) };
    private readonly TextBlock _midLabel = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 4, 0) };
    private readonly Border _legendHost = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly List<Button> _modeButtons = new();
    private readonly DataGrid _dayGrid = NewGrid(260);
    private readonly DataGrid _authorGrid = NewGrid(260);
    private readonly DataGrid _releases = NewGrid(300);
    private readonly TextBlock _dayTotal = new() { FontSize = 12.5, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _dayEmpty = new() { Text = "Nenhum dia com commit neste período.", Margin = new Thickness(0, 8, 0, 4), Visibility = Visibility.Collapsed };
    private readonly TextBlock _authorTotal = new() { FontSize = 12.5, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _authorEmpty = new() { Margin = new Thickness(0, 8, 0, 4), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _authorSearch = new() { Width = 170, ToolTip = "Buscar autor (Ctrl+F)" };
    private readonly TextBlock _releaseNote = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 8) };
    private readonly TextBlock _releaseEmpty = new() { Margin = new Thickness(0, 8, 0, 4), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
    private readonly List<Button> _releaseChips = new();
    private readonly TextBox _releaseSearch = new() { Width = 170, ToolTip = "Buscar versão" };
    private readonly ProgressBar _releaseProgress = new() { Height = 4, IsIndeterminate = true, Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed };
    private readonly Button _releaseRetry = new() { Content = "Tentar de novo", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed };
    private readonly StackPanel _releaseSection = new();
    private readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _stamp = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };

    // detalhe ao clicar num indicador
    private readonly Border _detailCard;
    private readonly TextBlock _detailTitle = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly DataGrid _detailGrid = NewGrid(240);
    private readonly TextBlock _detailEmpty = new() { Text = "Nenhum commit neste grupo.", Margin = new Thickness(0, 8, 0, 4), Visibility = Visibility.Collapsed };
    private readonly Button _detailCopyList = new() { Content = "Copiar lista", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 6, 0) };
    private readonly Button _detailCopyRev = new() { Content = "Copiar revisão", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 6, 0) };
    private readonly Button _detailJenkins = new() { Content = "Abrir no Jenkins", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 6, 0) };

    // resultado de exportar/copiar, na propria janela
    private readonly Border _banner;
    private readonly TextBlock _bannerText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _bannerActions = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };

    private ScrollViewer _scroll = null!;

    public ResumoWindow(Window owner, IEnumerable<LogEntry> entries, Func<CancellationToken, Task<IReadOnlyList<string>>>? listJobs = null,
        string? jenkinsUrl = null)
    {
        _entries = entries;
        _listJobs = listJobs;
        _jenkinsUrl = jenkinsUrl;
        Closed += (_, _) => _cts.Cancel();

        UiKit.StyleDialog(this, owner, "Resumo", 940);
        // janela maior, com rolagem e redimensionavel (StyleDialog e para janelas pequenas, de altura pelo conteudo)
        var work = SystemParameters.WorkArea;
        Width = Math.Min(940, work.Width - 40);
        Height = Math.Min(780, work.Height - 40);
        MinWidth = Math.Min(760, Width);
        MinHeight = Math.Min(480, Height);
        SizeToContent = SizeToContent.Manual;
        ResizeMode = ResizeMode.CanResize;

        // ---- tabelas
        AddNumber(_dayGrid, "Dia", nameof(DayStat.DayText), 150, right: false);
        AddNumber(_dayGrid, "Commits", nameof(DayStat.Commits), 70);
        AddNumber(_dayGrid, "Gerados", nameof(DayStat.Generated), 70);
        AddNumber(_dayGrid, "Erros", nameof(DayStat.Errors), 60);
        AddNumber(_dayGrid, "Tempo médio", nameof(DayStat.AvgText), 100);

        AddNumber(_authorGrid, "Autor", nameof(AuthorStat.Author), 170, right: false);
        AddNumber(_authorGrid, "Commits", nameof(AuthorStat.Commits), 70);
        AddNumber(_authorGrid, "Com erro", nameof(AuthorStat.Errors), 70);
        _authorGrid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Taxa de erro", Width = 130, SortMemberPath = nameof(AuthorStat.RateValue),
            CellTemplate = Template(@"<StackPanel Orientation=""Horizontal"" VerticalAlignment=""Center"">
  <ProgressBar Minimum=""0"" Maximum=""1"" Value=""{Binding RateValue, Mode=OneWay}"" Width=""60"" Height=""6"" BorderThickness=""0""
               Foreground=""{DynamicResource DangerBrush}"" Background=""{DynamicResource BorderBrush}""/>
  <TextBlock Text=""{Binding RateText}"" Margin=""8,0,0,0"" MinWidth=""34"" TextAlignment=""Right""/>
</StackPanel>")
        });

        _releases.RowHeight = double.NaN;
        _releases.MinRowHeight = 32;
        AddNumber(_releases, "Versão", nameof(ReleaseRow.Group), 190, right: false);
        AddNumber(_releases, "Última", nameof(ReleaseRow.Latest), 210, right: false);
        AddNumber(_releases, "Geradas", nameof(ReleaseRow.Releases), 70);
        _releases.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Situação", Width = 130, SortMemberPath = nameof(ReleaseRow.HasLatest),
            CellTemplate = Template(@"<Border CornerRadius=""9"" Padding=""8,2"" HorizontalAlignment=""Left"" VerticalAlignment=""Center"">
  <Border.Style><Style TargetType=""Border"">
    <Setter Property=""Background"" Value=""{DynamicResource WarningSoftBrush}""/>
    <Style.Triggers><DataTrigger Binding=""{Binding HasLatest}"" Value=""True""><Setter Property=""Background"" Value=""{DynamicResource SuccessSoftBrush}""/></DataTrigger></Style.Triggers>
  </Style></Border.Style>
  <TextBlock Text=""{Binding StateText}"" FontSize=""11.5"" FontWeight=""SemiBold"">
    <TextBlock.Style><Style TargetType=""TextBlock"">
      <Setter Property=""Foreground"" Value=""{DynamicResource WarningBrush}""/>
      <Style.Triggers><DataTrigger Binding=""{Binding HasLatest}"" Value=""True""><Setter Property=""Foreground"" Value=""{DynamicResource SuccessBrush}""/></DataTrigger></Style.Triggers>
    </Style></TextBlock.Style>
  </TextBlock>
</Border>")
        });
        _releases.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Destino", Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 220, SortMemberPath = nameof(ReleaseRow.Where),
            CellTemplate = Template(@"<TextBlock Text=""{Binding Where}"" TextWrapping=""Wrap"" FontSize=""12"" Margin=""0,5"" VerticalAlignment=""Center""/>")
        });

        // ---- topo fixo: titulo, periodo
        var header = UiKit.Header("Resumo", "Como estão as gerações de versão no período: totais, erros, tempos e releases.");
        var period = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        AutomationProperties.SetName(period, "Período do resumo");
        for (var i = 0; i < Periods.Length; i++)
        {
            var index = i;
            var b = new Button { Content = Periods[i].Text, MinWidth = 86, Height = 32, Margin = new Thickness(0, 0, 8, 0), ToolTip = $"{Periods[i].Text} (tecla {i + 1}; setas ← → trocam)" };
            AutomationProperties.SetName(b, "Período: " + Periods[i].Text);
            b.Click += (_, _) => SelectPeriod(index);
            _periodButtons.Add(b);
            period.Children.Add(b);
        }
        AutomationProperties.SetName(_customButton, "Período: escolher datas");
        _customButton.Click += (_, _) => ChooseRange();
        _periodButtons.Add(_customButton);
        period.Children.Add(_customButton);
        Muted(_periodText);
        period.Children.Add(_periodText);

        _banner = Banner("SuccessSoftBrush", "SuccessBrush", _bannerText);
        _banner.Child = null;
        var bannerStack = new StackPanel();
        var bannerTop = new Grid();
        bannerTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bannerTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var bannerClose = new Button { Content = "✕", Width = 28, Height = 28, MinHeight = 0, Padding = new Thickness(0), VerticalAlignment = VerticalAlignment.Top, ToolTip = "Fechar o aviso" };
        AutomationProperties.SetName(bannerClose, "Fechar o aviso");
        bannerClose.Click += (_, _) => _banner.Visibility = Visibility.Collapsed;
        Grid.SetColumn(bannerClose, 1);
        bannerTop.Children.Add(_bannerText);
        bannerTop.Children.Add(bannerClose);
        bannerStack.Children.Add(bannerTop);
        bannerStack.Children.Add(_bannerActions);
        _banner.Child = bannerStack;
        _banner.Margin = new Thickness(0, 0, 0, 8);

        // ---- indicadores
        var cards = new System.Windows.Controls.Primitives.UniformGrid { Rows = 2, Columns = 3, Margin = new Thickness(0, 0, -8, 4) };
        for (var i = 0; i < _cardSpecs.Length; i++) cards.Children.Add(NewCard(i));

        // ---- detalhe do indicador clicado
        var detailHead = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        detailHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        detailHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var detailButtons = new StackPanel { Orientation = Orientation.Horizontal };
        var detailClose = new Button { Content = "✕", Width = 28, Height = 28, MinHeight = 0, Padding = new Thickness(0), ToolTip = "Fechar a lista" };
        AutomationProperties.SetName(detailClose, "Fechar a lista de commits");
        detailClose.Click += (_, _) => ToggleDetail(null);
        foreach (var b in new[] { _detailCopyList, _detailCopyRev, _detailJenkins }) detailButtons.Children.Add(b);
        detailButtons.Children.Add(detailClose);
        Grid.SetColumn(detailButtons, 1);
        detailHead.Children.Add(_detailTitle);
        detailHead.Children.Add(detailButtons);
        AddNumber(_detailGrid, "Revisão", nameof(LogEntry.Revision), 90, right: false);
        AddNumber(_detailGrid, "Autor", nameof(LogEntry.Author), 120, right: false);
        AddNumber(_detailGrid, "Versão", nameof(LogEntry.Version), 210, right: false);
        AddNumber(_detailGrid, "Commit", nameof(LogEntry.CommitText), 130, right: false);
        AddNumber(_detailGrid, "Status", nameof(LogEntry.StatusText), 120, right: false);
        AutomationProperties.SetName(_detailGrid, "Commits do grupo escolhido");
        _detailEmpty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var detailBody = new StackPanel();
        detailBody.Children.Add(detailHead);
        detailBody.Children.Add(_detailGrid);
        detailBody.Children.Add(_detailEmpty);
        _detailCard = UiKit.Card(detailBody, new Thickness(0, 0, 0, 12));
        _detailCard.Visibility = Visibility.Collapsed;
        _detailGrid.SelectionChanged += (_, _) => UpdateDetailButtons();
        _detailCopyList.Click += (_, _) => CopyDetailList();
        _detailCopyRev.Click += (_, _) => { if (_detailGrid.SelectedItem is LogEntry en) Copy(en.Revision, "Revisão copiada."); };
        _detailJenkins.Click += (_, _) => OpenJenkins();

        // ---- grafico
        var chartHead = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        chartHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        chartHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var chartTitle = UiKit.FieldLabel("Commits por dia");
        chartTitle.ToolTip = "Clique ou Enter numa barra para ver o dia; as setas ← → percorrem os dias";
        chartTitle.VerticalAlignment = VerticalAlignment.Center;
        chartTitle.Margin = new Thickness(0);
        var modes = new StackPanel { Orientation = Orientation.Horizontal };
        AutomationProperties.SetName(_compare, "Comparar com o período anterior");
        _compare.Checked += (_, _) => DrawChart(_summary);
        _compare.Unchecked += (_, _) => DrawChart(_summary);
        modes.Children.Add(_compare);
        foreach (var (text, mode) in new[] { ("Commits", 0), ("Só erros", 1) })
        {
            var m = mode;
            var b = new Button { Content = text, Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(6, 0, 0, 0) };
            AutomationProperties.SetName(b, "Gráfico: " + text);
            b.Click += (_, _) => { _chartMode = m; UpdateModeButtons(); DrawChart(_summary); };
            _modeButtons.Add(b);
            modes.Children.Add(b);
        }
        Grid.SetColumn(modes, 1);
        chartHead.Children.Add(chartTitle);
        chartHead.Children.Add(modes);
        UpdateModeButtons();

        var chartHost = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        chartHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
        chartHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var lines = new Grid { Height = ChartHeight, IsHitTestVisible = false };
        foreach (var va in new[] { VerticalAlignment.Top, VerticalAlignment.Center, VerticalAlignment.Bottom })
        {
            var line = new System.Windows.Shapes.Rectangle { Height = 1, VerticalAlignment = va, Opacity = 0.7 };
            line.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "BorderBrush");
            lines.Children.Add(line);
        }
        Muted(_maxLabel);
        Muted(_midLabel);
        var labels = new Grid { Height = ChartHeight, IsHitTestVisible = false };
        labels.Children.Add(_maxLabel);
        labels.Children.Add(_midLabel);
        Grid.SetColumn(lines, 1);
        Grid.SetColumn(_chart, 1);
        chartHost.Children.Add(labels);
        chartHost.Children.Add(lines);
        chartHost.Children.Add(_chart);
        Grid.SetColumn(_overlay, 1);
        chartHost.Children.Add(_overlay);
        _chart.SizeChanged += (_, _) => DrawOverlay();

        _chartSection.Children.Add(chartHead);
        _chartSection.Children.Add(chartHost);
        _chartSection.Children.Add(_chartAxis);
        _chartSection.Children.Add(_legendHost);
        var chartCard = UiKit.Card(_chartSection, new Thickness(0, 0, 0, 12));

        // ---- por dia | por autor, lado a lado
        var dayPanel = new StackPanel();
        var dayTitle = UiKit.FieldLabel("Por dia");
        dayTitle.ToolTip = "Clique no título da coluna para ordenar";
        dayPanel.Children.Add(dayTitle);
        Muted(_dayTotal);
        _dayEmpty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        dayPanel.Children.Add(_dayGrid);
        dayPanel.Children.Add(_dayEmpty);
        dayPanel.Children.Add(_dayTotal);
        var authorHead = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        var authorTitle = UiKit.FieldLabel("Por autor");
        authorTitle.ToolTip = "Clique no título da coluna para ordenar";
        authorTitle.VerticalAlignment = VerticalAlignment.Center;
        authorTitle.Margin = new Thickness(0);
        var authorTools = new StackPanel { Orientation = Orientation.Horizontal };
        authorTools.Children.Add(_onlyErrAuthors);
        authorTools.Children.Add(_authorSearch);
        AutomationProperties.SetName(_onlyErrAuthors, "Só autores com erro");
        _onlyErrAuthors.Checked += (_, _) => ApplyAuthors();
        _onlyErrAuthors.Unchecked += (_, _) => ApplyAuthors();
        authorTools.Margin = new Thickness(0, 4, 0, 6);
        authorHead.Children.Add(authorTitle);
        authorHead.Children.Add(authorTools);
        AutomationProperties.SetName(_authorSearch, "Buscar autor");
        var authorPanel = new StackPanel();
        authorPanel.Children.Add(authorHead);
        Muted(_authorTotal);
        _authorEmpty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        authorPanel.Children.Add(_authorGrid);
        authorPanel.Children.Add(_authorEmpty);
        authorPanel.Children.Add(_authorTotal);
        _authorSearch.TextChanged += (_, _) => ApplyAuthors();
        var two = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        two.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 330 });
        two.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        two.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 330 });
        var dayCard = UiKit.Card(dayPanel, new Thickness(0));
        var authorCard = UiKit.Card(authorPanel, new Thickness(0));
        UiKit.Place(two, dayCard, 0, 0);
        UiKit.Place(two, authorCard, 2, 0);
        _twoGrid = two;
        _dayCardRef = dayCard;
        _authorCardRef = authorCard;

        // ---- releases
        _releaseSection.Children.Add(UiKit.FieldLabel("Releases"));
        var relHint = new TextBlock { Text = "A última de cada versão vai para VERSOES; as anteriores, para _VERSOES_INDIVIDUAIS.", FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        relHint.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _releaseSection.Children.Add(relHint);
        _releaseNote.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var relBar = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        relBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        relBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var chips = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < 3; i++)
        {
            var filter = (SummaryExtras.ReleaseFilter)i;
            var chip = new Button { Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 0) };
            chip.Click += (_, _) => { _releaseFilter = filter; ApplyReleases(); };
            _releaseChips.Add(chip);
            chips.Children.Add(chip);
        }
        Grid.SetColumn(_releaseSearch, 1);
        AutomationProperties.SetName(_releaseSearch, "Buscar versão");
        _releaseSearch.TextChanged += (_, _) => ApplyReleases();
        relBar.Children.Add(chips);
        relBar.Children.Add(_releaseSearch);
        _releaseEmpty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        AutomationProperties.SetLiveSetting(_releaseNote, AutomationLiveSetting.Polite);
        _releaseRetry.Click += async (_, _) => await LoadJobsAsync();
        _releaseSection.Children.Add(relBar);
        _releaseSection.Children.Add(_releaseProgress);
        _releaseSection.Children.Add(_releaseNote);
        _releaseSection.Children.Add(_releaseRetry);
        _releaseSection.Children.Add(_releases);
        _releaseSection.Children.Add(_releaseEmpty);
        var releaseCard = UiKit.Card(_releaseSection, new Thickness(0, 0, 0, 0));

        var headStack = new StackPanel();
        headStack.Children.Add(_headline);
        headStack.Children.Add(_attention);
        AutomationProperties.SetLiveSetting(_headline, AutomationLiveSetting.Polite);
        _content.Children.Add(UiKit.Card(headStack, new Thickness(0, 0, 0, 12)));
        _content.Children.Add(cards);
        _content.Children.Add(_detailCard);
        _content.Children.Add(chartCard);
        _content.Children.Add(two);
        _content.Children.Add(releaseCard);
        _note.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _empty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        Muted(_stamp);

        var body = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        body.Children.Add(_empty);
        body.Children.Add(_content);
        body.Children.Add(_note);
        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body, Focusable = false };

        // ---- rodape fixo
        var close = new Button { Content = "Fechar", Width = 90, Height = 34, IsCancel = true };
        var refresh = new Button { Content = "Atualizar (F5)", Padding = new Thickness(14, 0, 14, 0), Height = 34, Margin = new Thickness(0, 0, 8, 0), ToolTip = "Relê o histórico e consulta o Jenkins de novo" };
        refresh.Click += async (_, _) => await RefreshAllAsync();
        var copySummary = new Button { Content = "Copiar resumo", Padding = new Thickness(14, 0, 14, 0), Height = 34, Margin = new Thickness(0, 0, 8, 0), ToolTip = "Mostra o texto do período para você escolher o que incluir e copiar, em e-mail ou chat (Ctrl+C)" };
        copySummary.SetResourceReference(StyleProperty, "PrimaryButton");
        copySummary.Click += (_, _) => ShowCopyPreview();
        var export = new Button { Content = "Exportar ▾", Padding = new Thickness(16, 0, 16, 0), Height = 34, Margin = new Thickness(0, 0, 8, 0),
                                  ToolTip = "Salva dados do período em CSV para abrir no Excel (Ctrl+E)" };
        var menu = new ContextMenu { PlacementTarget = export, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        foreach (var (text, kind) in new[] { ("Commits do período…", "commits"), ("Resumo por dia…", "days"), ("Resumo por autor…", "authors") })
        {
            var mi = new MenuItem { Header = text };
            var k = kind;
            mi.Click += (_, _) => ExportCsv(k);
            menu.Items.Add(mi);
        }
        export.ContextMenu = menu;
        _exportMenu = menu;
        export.Click += (_, _) => { RebuildExportMenu(); menu.IsOpen = true; };
        _openExportMenu = () => { RebuildExportMenu(); menu.IsOpen = true; };
        AutomationProperties.SetName(export, "Exportar CSV");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(refresh);
        buttons.Children.Add(copySummary);
        buttons.Children.Add(export);
        buttons.Children.Add(close);
        var footer = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _stamp.Margin = new Thickness(0, 0, 12, 0);
        footer.Children.Add(_stamp);
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(buttons);

        var top = new StackPanel();
        top.Children.Add(header);
        top.Children.Add(period);
        top.Children.Add(_banner);

        var root = new DockPanel { Margin = new Thickness(24, 20, 24, 20) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(footer);
        root.Children.Add(_scroll);
        Content = root;

        foreach (var g in new[] { _dayGrid, _authorGrid, _releases, _detailGrid }) ForwardWheel(g);
        WireDrillDown();
        SizeChanged += (_, _) => ApplyLayout();
        AutomationProperties.SetLiveSetting(_stamp, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(_dayGrid, "Commits por dia");
        AutomationProperties.SetName(_authorGrid, "Commits por autor");
        AutomationProperties.SetName(_releases, "Releases por versão");
        AutomationProperties.SetLiveSetting(_banner, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(_chart, "Gráfico de commits por dia");

        // o dia com mais erros ganha fundo de aviso (alem do texto "mais erros" na coluna Dia)
        var dayRows = new Style(typeof(DataGridRow), _dayGrid.RowStyle);
        var worst = new DataTrigger { Binding = new System.Windows.Data.Binding(nameof(DayStat.IsWorst)), Value = true };
        worst.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("WarningSoftBrush")));
        dayRows.Triggers.Add(worst);
        _dayGrid.RowStyle = dayRows;

        PreviewKeyDown += OnKey;
        UpdatePeriodButtons();
        Refresh();
        Loaded += async (_, _) => await LoadJobsAsync();
    }

    private Action _openExportMenu = () => { };

    // ------------------------------------------------------------ pecas de interface

    private static DataTemplate Template(string inner) =>
        (DataTemplate)XamlReader.Parse(
            @"<DataTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"" xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"">" + inner + "</DataTemplate>");

    private UIElement NewCard(int index)
    {
        var (label, accent, group) = _cardSpecs[index];
        var l = new TextBlock { Text = label, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
        l.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var value = new TextBlock { FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 0) };
        value.SetResourceReference(TextBlock.ForegroundProperty, accent is "DangerBrush" or "SuccessBrush" ? accent : "TextBrush");
        _valueBlocks.Add(value);
        var delta = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), Visibility = Visibility.Collapsed };
        var sub = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var text = new StackPanel { Margin = new Thickness(10, 8, 8, 8) };
        text.Children.Add(l);
        text.Children.Add(value);
        text.Children.Add(delta);
        text.Children.Add(sub);
        var inner = new Grid();
        inner.Children.Add(text);
        if (group is not null)
        {
            // so os cartoes que abrem a lista de commits levam a seta
            var go = new TextBlock { Text = "▸", FontSize = 13, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 8, 0), IsHitTestVisible = false };
            go.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            inner.Children.Add(go);
        }
        var card = new Border { Child = inner, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 8, 8), ClipToBounds = true, Background = Brushes.Transparent };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        if (group is { } g)
        {
            card.Cursor = Cursors.Hand;
            card.Focusable = true;
            card.ToolTip = "Clique para ver os commits (Enter ou Espaço)";
            card.MouseLeftButtonUp += (_, _) => ToggleDetail(g);
            card.KeyDown += (_, e) =>
            {
                if (e.Key is Key.Enter or Key.Space) { e.Handled = true; ToggleDetail(g); }
            };
        }
        _cards.Add((value, sub, delta, card));
        return card;
    }

    private void SetCard(int index, string value, string sub, Variation? variation = null, string? against = null)
    {
        var (v, s, d, card) = _cards[index];
        v.Text = value;
        s.Text = sub;
        if (_cardSpecs[index].Accent == "DangerBrush") v.SetResourceReference(TextBlock.ForegroundProperty, value == "0" ? "TextBrush" : "DangerBrush");
        if (variation is null) d.Visibility = Visibility.Collapsed;
        else
        {
            d.Text = $"{variation.Text} vs. {against}" + (SummaryInsights.VariationWord(variation) is { Length: > 0 } word ? $" ({word})" : "");
            d.SetResourceReference(TextBlock.ForegroundProperty, variation.Trend switch
            {
                Trend.Better => "SuccessBrush",
                Trend.Worse => "DangerBrush",
                _ => "TextMutedBrush"
            });
            d.Visibility = Visibility.Visible;
        }
        var cmp = variation is null ? "" : $" Variação: {variation.Text} em relação a {against}" + (variation.Trend switch { Trend.Better => " (melhor).", Trend.Worse => " (pior).", _ => "." });
        AutomationProperties.SetName(card, $"{_cardSpecs[index].Label}: {value}. {sub}.{cmp}");
    }

    private void SelectPeriod(int index)
    {
        if (index == _selected) return;
        _selected = index;
        if (index < CustomIndex) s_period = index;
        UpdatePeriodButtons();
        Refresh();
    }

    /// <summary>Escolha ligada: fundo suave, borda e ✓, sem o estilo do botao de acao.</summary>
    private static void MarkOn(Button b, bool on, string? baseText)
    {
        if (on)
        {
            b.SetResourceReference(Control.BackgroundProperty, "PrimarySoftBrush");
            b.SetResourceReference(Control.BorderBrushProperty, "PrimaryBrush");
            b.FontWeight = FontWeights.SemiBold;
        }
        else
        {
            b.ClearValue(Control.BackgroundProperty);
            b.ClearValue(Control.BorderBrushProperty);
            b.FontWeight = FontWeights.Normal;
        }
        if (baseText is not null) b.Content = on ? "✓ " + baseText : baseText;
    }

    private void UpdatePeriodButtons()
    {
        for (var i = 0; i < _periodButtons.Count; i++)
        {
            var b = _periodButtons[i];
            MarkOn(b, i == _selected, i < Periods.Length ? Periods[i].Text : null);
        }
    }

    private void UpdateModeButtons()
    {
        for (var i = 0; i < _modeButtons.Count; i++)
        {
            MarkOn(_modeButtons[i], i == _chartMode, i == 0 ? "Commits" : "Só erros");
        }
    }

    /// <summary>Intervalo mostrado: um dos periodos prontos (terminando hoje) ou o escolhido pelo usuario.</summary>
    private (DateTime From, DateTime To) Range() => _selected == CustomIndex
        ? (_customFrom.Date, _customTo.Date)
        : (DateTime.Today.AddDays(-(Periods[Math.Max(0, _selected)].Days - 1)), DateTime.Today);

    /// <summary>Janelinha para escolher "de" e "até" (limitada aos dias de historico guardados).</summary>
    private void ChooseRange()
    {
        var today = DateTime.Today;
        var dlg = new Window();
        UiKit.StyleDialog(dlg, this, "Escolher período", 380);
        var from = new DatePicker { SelectedDate = _customFrom, DisplayDateStart = today.AddDays(-(MonitorService.HistoryDays - 1)), DisplayDateEnd = today };
        var to = new DatePicker { SelectedDate = _customTo, DisplayDateStart = today.AddDays(-(MonitorService.HistoryDays - 1)), DisplayDateEnd = today };
        AutomationProperties.SetName(from, "Data inicial");
        AutomationProperties.SetName(to, "Data final");
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
        error.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        var hint = new TextBlock { Text = $"O histórico guarda {MonitorService.HistoryDays} dias.", FontSize = 12.5, Margin = new Thickness(0, 10, 0, 0) };
        Muted(hint);
        var ok = new Button { Content = "Aplicar", Width = 100, Height = 34, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        ok.SetResourceReference(StyleProperty, "PrimaryButton");
        var cancel = new Button { Content = "Cancelar", Width = 100, Height = 34, IsCancel = true };
        ok.Click += (_, _) =>
        {
            var msg = SummaryExtras.ValidateRange(from.SelectedDate, to.SelectedDate, DateTime.Today, MonitorService.HistoryDays);
            if (msg is not null) { error.Text = msg; error.Visibility = Visibility.Visible; return; }
            dlg.DialogResult = true;
        };
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(UiKit.FieldLabel("De"));
        panel.Children.Add(from);
        var toLabel = UiKit.FieldLabel("Até");
        toLabel.Margin = new Thickness(0, 10, 0, 4);
        panel.Children.Add(toLabel);
        panel.Children.Add(to);
        panel.Children.Add(hint);
        panel.Children.Add(error);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        row.Children.Add(ok);
        row.Children.Add(cancel);
        panel.Children.Add(row);
        dlg.Content = panel;
        if (dlg.ShowDialog() != true) return;

        _customFrom = from.SelectedDate!.Value.Date;
        _customTo = to.SelectedDate!.Value.Date;
        _selected = CustomIndex;
        UpdatePeriodButtons();
        Refresh();
    }

    /// <summary>Coluna de texto; numeros alinhados a direita (cabecalho junto).</summary>
    private static void AddNumber(DataGrid grid, string header, string path, double width, bool right = true)
    {
        var col = new DataGridTextColumn { Header = header, Binding = new System.Windows.Data.Binding(path), Width = width };
        if (right)
        {
            var cell = new Style(typeof(TextBlock));
            cell.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            cell.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right));
            col.ElementStyle = cell;
            var head = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader), grid.ColumnHeaderStyle);
            head.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Right));
            col.HeaderStyle = head;
        }
        grid.Columns.Add(col);
    }

    /// <summary>A roda do mouse sobre uma tabela que ja chegou ao fim rola a janela, em vez de ficar presa na tabela.</summary>
    private void ForwardWheel(DataGrid grid) =>
        grid.PreviewMouseWheel += (_, e) =>
        {
            var inner = FindScrollViewer(grid);
            var atTop = inner is null || inner.VerticalOffset <= 0;
            var atBottom = inner is null || inner.VerticalOffset >= inner.ScrollableHeight;
            if (inner is null || inner.ScrollableHeight <= 0 || (e.Delta > 0 && atTop) || (e.Delta < 0 && atBottom))
            {
                e.Handled = true;
                _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset - e.Delta);
            }
        };

    private static ScrollViewer? FindScrollViewer(DependencyObject d)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var child = VisualTreeHelper.GetChild(d, i);
            if (child is ScrollViewer sv) return sv;
            if (FindScrollViewer(child) is { } found) return found;
        }
        return null;
    }

    internal static DataGrid NewGrid(double height)
    {
        var grid = new DataGrid
        {
            MaxHeight = height, IsReadOnly = true, AutoGenerateColumns = false, HeadersVisibility = DataGridHeadersVisibility.Column,
            CanUserAddRows = false, CanUserResizeRows = false, SelectionMode = DataGridSelectionMode.Single,
            SelectionUnit = DataGridSelectionUnit.FullRow, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            RowHeight = 30, BorderThickness = new Thickness(0, 1, 0, 0), VerticalGridLinesBrush = Brushes.Transparent,
            Background = Brushes.Transparent, RowBackground = Brushes.Transparent,
            AlternatingRowBackground = Brushes.Transparent
        };
        grid.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        grid.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
        grid.SetResourceReference(DataGrid.HorizontalGridLinesBrushProperty, "BorderBrush");

        var header = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
        header.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        header.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("TextMutedBrush")));
        header.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        header.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 6, 8, 6)));
        // o modelo padrao do sistema pinta de claro a coluna ordenada, mesmo no tema escuro
        header.Setters.Add(new Setter(Control.TemplateProperty, new DynamicResourceExtension("FlatHeaderTemplate")));
        grid.ColumnHeaderStyle = header;

        var cell = new Style(typeof(DataGridCell));
        cell.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        cell.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        cell.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 0, 8, 0)));
        cell.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        var selected = new Trigger { Property = DataGridCell.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("SelectionTextBrush")));
        cell.Triggers.Add(selected);
        grid.CellStyle = cell;

        var row = new Style(typeof(DataGridRow));
        row.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("HoverBrush")));
        row.Triggers.Add(hover);
        var rowSel = new Trigger { Property = DataGridRow.IsSelectedProperty, Value = true };
        rowSel.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("SelectionBrush")));
        row.Triggers.Add(rowSel);
        grid.RowStyle = row;
        // Sem linhas e com uma coluna "*", o WPF encolhe as colunas fixas ate 20 px: enquanto vazia, a largura pedida vira o minimo.
        void KeepWidths()
        {
            var empty = grid.Items.Count == 0;
            foreach (var c in grid.Columns)
                c.MinWidth = !empty ? grid.MinColumnWidth
                    : c.Width.IsAbsolute ? c.Width.Value
                    : c.Width.IsStar ? 160 : grid.MinColumnWidth;
        }
        grid.Loaded += (_, _) => KeepWidths();
        ((System.Collections.Specialized.INotifyCollectionChanged)grid.Items).CollectionChanged += (_, _) => KeepWidths();
        return grid;
    }

    internal static void AddColumn(DataGrid grid, string header, string path, double width) =>
        grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new System.Windows.Data.Binding(path), Width = width });

    // ------------------------------------------------------------ grafico

    private static StackPanel Legend(Summary s)
    {
        var others = Math.Max(0, s.Commits - s.Generated - s.Errors);
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (text, count, brush) in new[] { ("Gerados", s.Generated, "SuccessBrush"), ("Erros", s.Errors, "DangerBrush"), ("Outros", others, "BorderStrongBrush") })
        {
            var dot = new System.Windows.Shapes.Rectangle { Width = 10, Height = 10, RadiusX = 2, RadiusY = 2, Margin = new Thickness(0, 0, 5, 0) };
            dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brush);
            var label = new TextBlock { Text = $"{text} {count}", FontSize = 12.5, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            panel.Children.Add(dot);
            panel.Children.Add(label);
        }
        return panel;
    }

    /// <summary>Barras empilhadas por dia (todos os dias do periodo, inclusive os sem commit); o dia de hoje fica com o fundo destacado.</summary>
    private void DrawChart(Summary s)
    {
        var days = s.Days;
        _chart.Children.Clear();
        _chartAxis.Children.Clear();
        _chartAxis.ColumnDefinitions.Clear();
        _chartSection.Parent?.SetValue(UIElement.VisibilityProperty, days <= 1 ? Visibility.Collapsed : Visibility.Visible);   // 1 dia so: a tabela basta
        _legendHost.Child = Legend(s);
        if (days <= 1) return;

        AutomationProperties.SetName(_chart,
            $"Commits por dia de {s.From:dd/MM} a {s.To:dd/MM}: {s.Commits} commits, {s.Generated} gerados, {s.Errors} com erro.");

        var onlyErrors = _chartMode == 1;
        var byDay = s.ByDay.ToDictionary(d => d.Day);
        var seriesMode = onlyErrors ? 2 : 0;
        _curSeries = SummaryInsights.DailySeries(_entries, s.From, days, seriesMode);
        var comparing = _compare.IsChecked == true && _prevAvailable;
        _prevSeries = comparing ? SummaryInsights.PreviousSeries(_entries, s.From, days, seriesMode) : [];
        var max = Math.Max(1, Math.Max(_curSeries.DefaultIfEmpty(0).Max(), _prevSeries.DefaultIfEmpty(0).Max()));
        _maxLabel.Text = max.ToString();
        _midLabel.Text = max >= 2 ? (max / 2).ToString() : "";
        for (var i = 0; i < days; i++)
        {
            var day = s.From.AddDays(i);
            byDay.TryGetValue(day, out var stat);
            var commits = stat?.Commits ?? 0;
            var generated = stat?.Generated ?? 0;
            var errors = stat?.Errors ?? 0;
            var others = commits - generated - errors;
            var isToday = day == DateTime.Today;
            var tip = $"{day:dd/MM/yyyy (ddd)}{(isToday ? " - hoje" : "")}\n{commits} commit(s): {generated} gerado(s), {errors} com erro, {others} outro(s)"
                      + (comparing && i < _prevSeries.Length ? $"\nDia equivalente do período anterior: {_prevSeries[i]}" : "");

            var column = new Grid
            {
                Margin = new Thickness(days > 30 ? 0.5 : 2, 0, days > 30 ? 0.5 : 2, 0), Background = Brushes.Transparent,
                ToolTip = tip, Cursor = commits > 0 ? Cursors.Hand : Cursors.Arrow, Focusable = true
            };
            ToolTipService.SetInitialShowDelay(column, 100);
            AutomationProperties.SetName(column, tip.Replace("\n", ": "));
            void Rest()
            {
                if (isToday) column.SetResourceReference(Panel.BackgroundProperty, "PrimarySoftBrush");
                else column.Background = Brushes.Transparent;
            }
            Rest();
            column.MouseEnter += (_, _) => column.SetResourceReference(Panel.BackgroundProperty, "HoverBrush");
            column.MouseLeave += (_, _) => { if (!column.IsKeyboardFocused) Rest(); };
            column.GotKeyboardFocus += (_, _) => column.SetResourceReference(Panel.BackgroundProperty, "SelectionBrush");
            column.LostKeyboardFocus += (_, _) => Rest();
            var captured = day;
            column.MouseLeftButtonUp += (_, _) => SelectDay(captured);
            column.KeyDown += (_, e) =>
            {
                if (e.Key is Key.Enter or Key.Space) { e.Handled = true; SelectDay(captured); }
                else if (e.Key is Key.Left or Key.Right)
                {
                    e.Handled = true;
                    column.MoveFocus(new TraversalRequest(e.Key == Key.Right ? FocusNavigationDirection.Next : FocusNavigationDirection.Previous));
                }
            };

            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
            // de cima para baixo: Outros, Erros, Gerados (os gerados ficam na base); no modo "so erros", so os erros
            var parts = onlyErrors
                ? new[] { (errors, "DangerBrush") }
                : new[] { (others, "BorderStrongBrush"), (errors, "DangerBrush"), (generated, "SuccessBrush") };
            foreach (var (count, brush) in parts)
            {
                if (count <= 0) continue;
                var bar = new System.Windows.Shapes.Rectangle { Height = Math.Max(2, (ChartHeight - 2) * count / max), RadiusX = 1, RadiusY = 1 };
                bar.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brush);
                stack.Children.Add(bar);
            }
            if ((onlyErrors ? errors : commits) == 0)   // dia sem o que o grafico mostra: marca fina na base, para a escala continuar legivel
            {
                var tick = new System.Windows.Shapes.Rectangle { Height = 1 };
                tick.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "BorderStrongBrush");
                stack.Children.Add(tick);
            }
            column.Children.Add(stack);
            _chart.Children.Add(column);
        }

        // eixo: varias datas (primeira e ultima sempre), espacadas por igual
        var ticks = SummaryInsights.AxisTicks(s.From, days, SummaryInsights.AxisLabelCount(days));
        for (var i = 0; i < ticks.Count; i++) _chartAxis.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < ticks.Count; i++)
        {
            var last = i == ticks.Count - 1;
            var text = ticks[i].Text + (last && s.To == DateTime.Today ? " (hoje)" : "");
            var t = new TextBlock
            {
                Text = text, FontSize = 12.5,
                HorizontalAlignment = i == 0 ? HorizontalAlignment.Left : last ? HorizontalAlignment.Right : HorizontalAlignment.Center
            };
            t.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            Grid.SetColumn(t, i);
            _chartAxis.Children.Add(t);
        }

        // legenda: media e periodo anterior
        var avg = SummaryInsights.Average(_curSeries);
        var extra = new TextBlock { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Text = $"Média {avg:0.#}/dia (traço fino) · máx. {max}/dia" + (comparing ? " · tracejado grosso: período anterior" : "") };
        extra.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        if (_legendHost.Child is StackPanel lp) lp.Children.Add(extra);
        DrawOverlay();
    }

    /// <summary>Linha da media e (se ligado) linha tracejada do periodo anterior, por cima das barras.</summary>
    private void DrawOverlay()
    {
        _overlay.Children.Clear();
        var n = _curSeries.Length;
        var w = _chart.ActualWidth;
        if (n <= 1 || w <= 0) return;
        var max = Math.Max(1, Math.Max(_curSeries.Max(), _prevSeries.DefaultIfEmpty(0).Max()));
        double Y(double v) => ChartHeight - 1 - (ChartHeight - 2) * v / max;

        var avgY = Y(SummaryInsights.Average(_curSeries));
        var avg = new System.Windows.Shapes.Line { X1 = 0, X2 = w, Y1 = avgY, Y2 = avgY, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 2, 3 } };
        avg.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "TextMutedBrush");
        _overlay.Children.Add(avg);

        if (_prevSeries.Length == n)
        {
            var line = new System.Windows.Shapes.Polyline { StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 4, 3 }, StrokeLineJoin = PenLineJoin.Round };
            line.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "PrimaryBrush");
            for (var i = 0; i < n; i++) line.Points.Add(new Point((i + 0.5) * w / n, Y(_prevSeries[i])));
            _overlay.Children.Add(line);
        }
    }

    /// <summary>Linha pequena da evolucao diaria dentro do cartao (enfeite; some quando nao ha o que mostrar).</summary>
    private static void DrawSpark(System.Windows.Shapes.Polyline spark, int[] series)
    {
        spark.Points.Clear();
        if (series.Length < 2 || series.Max() == 0) { spark.Visibility = Visibility.Collapsed; return; }
        var max = series.Max();
        for (var i = 0; i < series.Length; i++) spark.Points.Add(new Point(i * 100.0 / (series.Length - 1), 100 - series[i] * 100.0 / max));
        spark.Visibility = Visibility.Visible;
    }

    /// <summary>Clicar numa barra seleciona o dia na tabela "Por dia".</summary>
    private void SelectDay(DateTime day)
    {
        var item = (_dayGrid.ItemsSource as IEnumerable<DayStat>)?.FirstOrDefault(d => d.Day == day);
        if (item is null) { _stamp.Text = $"Sem commits em {day:dd/MM/yyyy}."; return; }
        _dayGrid.SelectedItem = item;
        _dayGrid.ScrollIntoView(item);
        _dayGrid.BringIntoView();
        _stamp.Text = $"{day:dd/MM/yyyy}: {item.Commits} commit(s), {item.Generated} gerado(s), {item.Errors} com erro.";
    }

    // ------------------------------------------------------------ detalhe dos indicadores

    private void ToggleDetail(SummaryGroup? group)
    {
        _detailGroup = group is { } g && g == _detailGroup ? null : group;
        _detailCustom = null;
        RefreshDetail();
        if (_detailGroup is not null) _detailCard.BringIntoView();
    }

    private void RefreshDetail()
    {
        for (var i = 0; i < _cards.Count; i++)
        {
            var selected = _cardSpecs[i].Group is { } g && g == _detailGroup;
            _cards[i].Card.SetResourceReference(Border.BorderBrushProperty, selected ? "PrimaryBrush" : "BorderBrush");
            _cards[i].Card.BorderThickness = new Thickness(selected ? 2 : 1);
        }
        if (_detailGroup is null && _detailCustom is null) { _detailCard.Visibility = Visibility.Collapsed; return; }
        var (from, to) = Range();
        List<LogEntry> rows;
        if (_detailCustom is { } custom) { rows = custom.Rows; _detailTitle.Text = $"{custom.Title}: {rows.Count} commit(s)"; }
        else
        {
            rows = SummaryExtras.Select(_entries, from, to, _detailGroup!.Value);
            _detailTitle.Text = $"{SummaryExtras.GroupTitle(_detailGroup.Value)}: {rows.Count} commit(s)";
        }
        _detailGrid.ItemsSource = rows;
        _detailGrid.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _detailEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _detailCopyList.IsEnabled = rows.Count > 0;
        _detailCard.Visibility = Visibility.Visible;
        UpdateDetailButtons();
    }

    private void UpdateDetailButtons()
    {
        var entry = _detailGrid.SelectedItem as LogEntry;
        _detailCopyRev.IsEnabled = entry is not null;
        _detailCopyRev.ToolTip = entry is null ? "Selecione um commit na lista." : null;
        var url = entry is null || string.IsNullOrWhiteSpace(_jenkinsUrl) ? null : JenkinsClient.BuildUrl(_jenkinsUrl, entry.Version, entry.BuildNumber);
        _detailJenkins.IsEnabled = url is not null;
        _detailJenkins.ToolTip = string.IsNullOrWhiteSpace(_jenkinsUrl) ? "Configure a URL do Jenkins em Configurações."
            : entry is null ? "Selecione um commit na lista." : url is null ? "Esta versão não tem página no Jenkins." : url.AbsoluteUri;
    }

    private void OpenJenkins()
    {
        if (_detailGrid.SelectedItem is not LogEntry entry || string.IsNullOrWhiteSpace(_jenkinsUrl)) return;
        if (JenkinsClient.BuildUrl(_jenkinsUrl, entry.Version, entry.BuildNumber) is not { } url) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowBanner("Não foi possível abrir o Jenkins: " + ex.Message, "error");
        }
    }

    private void CopyDetailList()
    {
        if (_detailGrid.ItemsSource is not IEnumerable<LogEntry> rows) return;
        var text = string.Join(Environment.NewLine, rows.Select(e => $"{e.Revision} | {e.Author} | {e.Version} | {e.CommitText} | {e.StatusText}"));
        Copy(text, "Lista copiada.");
    }

    // ------------------------------------------------------------ copiar, exportar e avisos

    private void Copy(string text, string done)
    {
        try { Clipboard.SetText(text); ShowBanner("✓ " + done, "ok"); }
        catch (System.Runtime.InteropServices.COMException) { ShowBanner("Não foi possível copiar para a área de transferência.", "error"); }
    }

    private void ShowBanner(string text, string kind, string? path = null)
    {
        var (bg, fg) = kind switch
        {
            "ok" => ("SuccessSoftBrush", "SuccessBrush"),
            "warn" => ("WarningSoftBrush", "WarningBrush"),
            _ => ("DangerSoftBrush", "DangerBrush")
        };
        _banner.SetResourceReference(Border.BackgroundProperty, bg);
        _bannerText.SetResourceReference(TextBlock.ForegroundProperty, fg);
        _bannerText.Text = text;
        _bannerActions.Children.Clear();
        if (path is not null)
        {
            var open = new Button { Content = "Abrir pasta", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 0) };
            open.Click += (_, _) =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { _bannerText.Text += "\nNão foi possível abrir a pasta: " + ex.Message; }
            };
            var copy = new Button { Content = "Copiar caminho", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0) };
            copy.Click += (_, _) => { try { Clipboard.SetText(path); copy.Content = "✓ Copiado"; } catch (System.Runtime.InteropServices.COMException) { copy.Content = "Não foi possível copiar"; } };
            _bannerActions.Children.Add(open);
            _bannerActions.Children.Add(copy);
        }
        _bannerActions.Visibility = path is null ? Visibility.Collapsed : Visibility.Visible;
        _banner.Visibility = Visibility.Visible;
    }

    private void ExportCsv(string kind)
    {
        var (from, to) = Range();
        var csv = kind switch
        {
            "days" => CsvExporter.BuildByDay(_summary),
            "authors" => CsvExporter.BuildByAuthor(_summary),
            _ => CsvExporter.Build(_entries, from, to)
        };
        var rows = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length - 1;
        if (rows == 0)
        {
            ShowBanner("Não há dados no período escolhido para exportar.", "warn");
            return;
        }

        var prefix = kind switch { "days" => "porDia", "authors" => "porAutor", _ => "commits" };
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Exportar CSV",
            Filter = "CSV (*.csv)|*.csv",
            FileName = SummaryInsights.ExportFileName(prefix, from, to),
            DefaultExt = ".csv",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            CsvExporter.Save(dialog.FileName, csv);
            AppLog.Info($"CSV exportado ({prefix}): {dialog.FileName} ({rows} linhas).");
            _recentExports.Remove(dialog.FileName);
            _recentExports.Insert(0, dialog.FileName);
            if (_recentExports.Count > 5) _recentExports.RemoveAt(5);
            ShowBanner($"{rows} linha(s) salvas em {dialog.FileName}", "ok", dialog.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Nao foi possivel exportar o CSV.", ex);
            ShowBanner("Não foi possível salvar: " + ex.Message + "\nSe o arquivo estiver aberto no Excel, feche-o e tente de novo.", "error");
        }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var typing = Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or DatePicker;
        var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (e.Key == Key.F5) { e.Handled = true; _ = RefreshAllAsync(); }
        else if (ctrl && e.Key == Key.E) { e.Handled = true; _openExportMenu(); }
        else if (ctrl && e.Key == Key.F) { e.Handled = true; _authorSearch.Focus(); _authorSearch.SelectAll(); }
        else if (ctrl && e.Key == Key.C && !typing && Keyboard.FocusedElement is not DataGrid and not DataGridCell)
        {
            e.Handled = true;
            ShowCopyPreview();
        }
        else if (!typing && Keyboard.Modifiers == ModifierKeys.None)
        {
            var n = e.Key switch { Key.D1 or Key.NumPad1 => 1, Key.D2 or Key.NumPad2 => 2, Key.D3 or Key.NumPad3 => 3, Key.D4 or Key.NumPad4 => 4, Key.D5 or Key.NumPad5 => 5, _ => 0 };
            if (n is >= 1 and <= 4) { e.Handled = true; SelectPeriod(n - 1); }
            else if (n == 5) { e.Handled = true; ChooseRange(); }
            else if (e.Key is Key.Left or Key.Right && Keyboard.FocusedElement is Button fb && _periodButtons.IndexOf(fb) is var fi and >= 0 and < 4)
            {
                e.Handled = true;
                var next = SummaryInsights.StepPeriod(fi, e.Key == Key.Right ? 1 : -1, 4);
                SelectPeriod(next);
                _periodButtons[next].Focus();
            }
        }
    }

    // ------------------------------------------------------------ tabelas: detalhe, menus e layout

    private void WireDrillDown()
    {
        // duplo clique / Enter numa linha abre os commits dela no mesmo painel dos indicadores
        void Open(DataGrid g, Action<object> action)
        {
            g.MouseDoubleClick += (_, e) => { if (RowOf(e.OriginalSource) && g.SelectedItem is { } it) action(it); };
            g.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter && g.SelectedItem is { } it) { e.Handled = true; action(it); } };
        }
        Open(_dayGrid, it => ShowDayDetail((DayStat)it));
        Open(_authorGrid, it => ShowAuthorDetail((AuthorStat)it));

        AttachMenu(_dayGrid, ("Ver os commits do dia", it => ShowDayDetail((DayStat)it)),
            ("Copiar a linha", it => { var d = (DayStat)it; Copy($"{d.Day:dd/MM/yyyy}\t{d.Commits}\t{d.Generated}\t{d.Errors}\t{d.AvgText}", "Linha copiada."); }));
        AttachMenu(_authorGrid, ("Ver os commits do autor", it => ShowAuthorDetail((AuthorStat)it)),
            ("Copiar a linha", it => { var a = (AuthorStat)it; Copy($"{a.Author}\t{a.Commits}\t{a.Errors}\t{a.RateText}", "Linha copiada."); }));
        AttachMenu(_releases, ("Copiar a versão (última)", it => Copy(((ReleaseRow)it).Latest, "Versão copiada.")),
            ("Copiar a linha", it => { var r = (ReleaseRow)it; Copy($"{r.Group}\t{r.Latest}\t{r.Generated}\t{r.StateText}\t{r.Where}", "Linha copiada."); }));
    }

    private static bool RowOf(object source) =>
        source is DependencyObject d && FindAncestor<DataGridRow>(d) is not null;

    private static T? FindAncestor<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null && d is not T) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    private static void AttachMenu(DataGrid grid, params (string Text, Action<object> Do)[] items)
    {
        var menu = new ContextMenu();
        foreach (var (text, act) in items)
        {
            var mi = new MenuItem { Header = text };
            mi.Click += (_, _) => { if (grid.SelectedItem is { } it) act(it); };
            menu.Items.Add(mi);
        }
        grid.ContextMenu = menu;
        grid.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject) is { } row) row.IsSelected = true;
            else e.Handled = true;   // fora das linhas: sem menu
        };
    }

    private void ShowDayDetail(DayStat d)
    {
        _detailGroup = null;
        _detailCustom = ($"Commits de {d.Day:dd/MM/yyyy}", SummaryInsights.ForDay(_entries, d.Day));
        RefreshDetail();
        _detailCard.BringIntoView();
    }

    private void ShowAuthorDetail(AuthorStat a)
    {
        var (from, to) = Range();
        _detailGroup = null;
        _detailCustom = ($"Commits de {a.Author}", SummaryInsights.ForAuthor(_entries, from, to, a.Author));
        RefreshDetail();
        _detailCard.BringIntoView();
    }

    /// <summary>Em janela estreita as tabelas "Por dia" e "Por autor" ficam uma sobre a outra.</summary>
    private void ApplyLayout()
    {
        var narrow = ActualWidth > 0 && ActualWidth < 900;
        if (narrow == _stacked) return;
        _stacked = narrow;
        _twoGrid.ColumnDefinitions.Clear();
        _twoGrid.RowDefinitions.Clear();
        if (narrow)
        {
            _twoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _twoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _twoGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) });
            _twoGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(_dayCardRef, 0); Grid.SetRow(_dayCardRef, 0);
            Grid.SetColumn(_authorCardRef, 0); Grid.SetRow(_authorCardRef, 2);
        }
        else
        {
            _twoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 330 });
            _twoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            _twoGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 330 });
            Grid.SetColumn(_dayCardRef, 0); Grid.SetRow(_dayCardRef, 0);
            Grid.SetColumn(_authorCardRef, 2); Grid.SetRow(_authorCardRef, 0);
        }
    }

    // ------------------------------------------------------------ copiar com previa e exportados recentes

    /// <summary>Mostra o texto do resumo antes de copiar, com o que incluir; tambem copia como tabela para o Excel.</summary>
    private void ShowCopyPreview()
    {
        var dlg = new Window { Title = "Copiar resumo", Width = 620, Height = 520, MinWidth = 460, MinHeight = 380, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, FontFamily = new FontFamily("Segoe UI"), FontSize = 13 };
        dlg.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        dlg.SetResourceReference(ForegroundProperty, "TextBrush");
        ThemeManager.Attach(dlg);

        var box = new TextBox { IsReadOnly = true, AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Consolas"), TextWrapping = TextWrapping.NoWrap };
        AutomationProperties.SetName(box, "Texto do resumo");
        var cDays = new CheckBox { Content = "Incluir por dia", Margin = new Thickness(0, 0, 14, 0) };
        var cAuthors = new CheckBox { Content = "Incluir por autor", Margin = new Thickness(0, 0, 14, 0) };
        var cRel = new CheckBox { Content = "Incluir releases" };
        void Rebuild() => box.Text = SummaryInsights.ReportText(_summary, cDays.IsChecked == true, cAuthors.IsChecked == true, cRel.IsChecked == true ? _allReleases : null);
        foreach (var c in new[] { cDays, cAuthors, cRel }) { c.Checked += (_, _) => Rebuild(); c.Unchecked += (_, _) => Rebuild(); }
        cRel.IsEnabled = _allReleases.Count > 0;
        Rebuild();

        var copy = new Button { Content = "Copiar texto", Width = 120, Height = 34, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        copy.SetResourceReference(StyleProperty, "PrimaryButton");
        var table = new Button { Content = "Tabela por dia", Height = 34, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0), ToolTip = "Copia a tabela por dia separada por TAB: cola direto no Excel" };
        var tableA = new Button { Content = "Tabela por autor", Height = 34, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0), ToolTip = "Copia a tabela por autor separada por TAB: cola direto no Excel" };
        var cancel = new Button { Content = "Fechar", Width = 90, Height = 34, IsCancel = true };
        copy.Click += (_, _) => { dlg.Close(); Copy(box.Text, "Resumo copiado."); };
        table.Click += (_, _) => { dlg.Close(); Copy(SummaryInsights.Tsv(_summary, "days"), "Tabela por dia copiada (cole no Excel)."); };
        tableA.Click += (_, _) => { dlg.Close(); Copy(SummaryInsights.Tsv(_summary, "authors"), "Tabela por autor copiada (cole no Excel)."); };

        var opts = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        opts.Children.Add(cDays); opts.Children.Add(cAuthors); opts.Children.Add(cRel);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(table); buttons.Children.Add(tableA); buttons.Children.Add(copy); buttons.Children.Add(cancel);
        var root = new DockPanel { Margin = new Thickness(20) };
        DockPanel.SetDock(opts, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(opts); root.Children.Add(buttons); root.Children.Add(box);
        dlg.Content = root;
        dlg.Loaded += (_, _) => copy.Focus();
        dlg.ShowDialog();
    }

    /// <summary>Itens fixos do menu Exportar + os ultimos arquivos salvos (abrir a pasta).</summary>
    private void RebuildExportMenu()
    {
        while (_exportMenu.Items.Count > 3) _exportMenu.Items.RemoveAt(3);
        var existing = _recentExports.Where(File.Exists).ToList();
        if (existing.Count == 0) return;
        _exportMenu.Items.Add(new Separator());
        _exportMenu.Items.Add(new MenuItem { Header = "Últimos arquivos (abrir a pasta)", IsEnabled = false });
        foreach (var path in existing)
        {
            var p = path;
            var mi = new MenuItem { Header = Path.GetFileName(p) };
            mi.Click += (_, _) =>
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{p}\"") { UseShellExecute = true }); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { ShowBanner("Não foi possível abrir a pasta: " + ex.Message, "error"); }
            };
            _exportMenu.Items.Add(mi);
        }
    }

    // ------------------------------------------------------------ dados

    /// <summary>Consulta os jobs do Jenkins (so leitura, ate 15 s) e refaz a secao Releases; sem Jenkins, ela usa so o que foi gerado.</summary>
    private async Task LoadJobsAsync()
    {
        if (_listJobs is null) { _jobsLoaded = true; RefreshReleases(); return; }
        _loadingJobs = true;
        _jobsFailed = false;
        RefreshReleases();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            _jobs = await _listJobs(timeout.Token);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { return; }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or UriFormatException
                                      or System.Text.Json.JsonException or ArgumentException)
        {
            _jobsFailed = true;
            _jobsError = ex is OperationCanceledException ? "tempo esgotado (15 s)" : ex.Message;
            AppLog.Warn("Resumo: nao foi possivel consultar a ultima release no Jenkins.", ex);
        }
        _loadingJobs = false;
        _jobsLoaded = true;
        RefreshReleases();
    }

    private async Task RefreshAllAsync()
    {
        Refresh();
        await LoadJobsAsync();
    }

    private void RefreshReleases()
    {
        var (from, to) = Range();
        var inPeriod = _entries.Where(e => e.Timestamp.Date >= from && e.Timestamp.Date <= to).ToList();
        var r = ReleaseSummary.Calculate(inPeriod, _jobs);
        _allReleases = r.Rows;
        _releaseSection.Parent?.SetValue(UIElement.VisibilityProperty, r.Versions == 0 && r.Unknown == 0 ? Visibility.Collapsed : Visibility.Visible);
        _releaseProgress.Visibility = _loadingJobs ? Visibility.Visible : Visibility.Collapsed;
        _releaseRetry.Visibility = _jobsFailed ? Visibility.Visible : Visibility.Collapsed;
        var source = _loadingJobs ? "Consultando o Jenkins para saber a última release…"
            : _jobsFailed ? $"Não foi possível consultar o Jenkins ({_jobsError}): a última release foi estimada só pelo que foi gerado no período."
            : r.FromJenkins ? "" : "Jenkins indisponível ou não configurado: a última release foi estimada só pelo que foi gerado no período.";
        _releaseNote.Text = $"{r.LatestCount} versão(ões) com a última release gerada, {r.OlderCount} release(s) anterior(es)" +
                            (r.Unknown > 0 ? $", {r.Unknown} sem número de build no nome (fora da regra)" : "") + "." +
                            (source.Length > 0 ? "\n" + source : "");
        ApplyReleases();
    }

    /// <summary>Aplica o filtro e a busca da secao Releases e atualiza as contagens dos botoes.</summary>
    private void ApplyReleases()
    {
        var labels = new[] { "Todas", "Última gerada", "Só anteriores" };
        for (var i = 0; i < _releaseChips.Count; i++)
        {
            var f = (SummaryExtras.ReleaseFilter)i;
            var count = SummaryExtras.FilterReleases(_allReleases, f, _releaseSearch.Text).Count;
            _releaseChips[i].Content = (f == _releaseFilter ? "✓ " : "") + $"{labels[i]} · {count}";
            AutomationProperties.SetName(_releaseChips[i], $"Releases: {labels[i]}, {count}");
            MarkOn(_releaseChips[i], f == _releaseFilter, null);
        }
        var rows = SummaryExtras.FilterReleases(_allReleases, _releaseFilter, _releaseSearch.Text);
        _releases.ItemsSource = rows;
        var any = rows.Count > 0;
        _releases.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        _releaseEmpty.Visibility = !any && _allReleases.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _releaseEmpty.Text = string.IsNullOrWhiteSpace(_releaseSearch.Text) ? "Nenhuma versão neste filtro." : $"Nenhuma versão com “{_releaseSearch.Text.Trim()}”.";
    }

    private void ApplyAuthors()
    {
        var all = _summary.ByAuthor;
        var rows = SummaryInsights.FilterAuthors(all, _authorSearch.Text, _onlyErrAuthors.IsChecked == true);
        _authorGrid.ItemsSource = rows;
        _authorGrid.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _authorEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _authorEmpty.Text = all.Count == 0 ? "Nenhum autor neste período." : _onlyErrAuthors.IsChecked == true && string.IsNullOrWhiteSpace(_authorSearch.Text) ? "Nenhum autor teve erro neste período." : $"Nenhum autor com “{_authorSearch.Text.Trim()}”.";
        var filtered = !string.IsNullOrWhiteSpace(_authorSearch.Text) || _onlyErrAuthors.IsChecked == true;
        _authorTotal.Text = all.Count == 0 ? "" : filtered ? $"{rows.Count} de {all.Count} autor(es)" : $"{all.Count} autor(es)";
    }

    private void Refresh()
    {
        var (from, to) = Range();
        var days = (to - from).Days + 1;
        var s = SummaryCalculator.Calculate(_entries, from, to);
        _summary = s;
        _detailCustom = null;

        _periodText.Text = s.From == s.To ? $"{s.From:dd/MM/yyyy}" : $"de {s.From:dd/MM/yyyy} a {s.To:dd/MM/yyyy} ({days} dias)";
        _empty.Visibility = s.Commits == 0 ? Visibility.Visible : Visibility.Collapsed;
        _content.Visibility = s.Commits == 0 ? Visibility.Collapsed : Visibility.Visible;

        // comparacao com o periodo anterior de mesmo tamanho (so quando o historico chega la)
        Summary? prev = SummaryExtras.CoversPrevious(_entries, from, days)
            ? SummaryCalculator.Calculate(_entries, from.AddDays(-days), from.AddDays(-1)) : null;
        var against = SummaryExtras.PreviousLabel(days);
        Variation? Cmp(double cur, double? old, bool? worse) => prev is null ? null : SummaryExtras.Compare(cur, old, worse);

        SetCard(0, s.Commits.ToString(), $"{s.ByDay.Count} dia(s) com commit", Cmp(s.Commits, prev?.Commits, null), against);
        SetCard(1, s.Generated.ToString(), s.Commits > 0 ? $"{(double)s.Generated / s.Commits:P0} dos commits" : "", Cmp(s.Generated, prev?.Generated, false), against);
        SetCard(2, s.Errors.ToString(), s.ErrorRate is { } r ? $"Taxa de erro {r:P0} ({s.Errors} de {s.Generated + s.Errors} gerações terminadas)" : "Nenhuma geração terminada",
            Cmp(s.Errors, prev?.Errors, true), against);
        SetCard(3, s.InProgress.ToString(), $"{s.Pending} pendente(s), {s.Ignored} ignorado(s)");
        SetCard(4, SummaryCalculator.Format(s.AvgBuild), s.BuildsMeasured > 0 ? $"maior {SummaryCalculator.Format(s.MaxBuild)}, {s.BuildsMeasured} medida(s)" : "sem medidas no período",
            Cmp(s.AvgBuild?.Ticks ?? 0, prev?.AvgBuild?.Ticks, true), against);
        SetCard(5, SummaryCalculator.Format(s.AvgCommitToReady), "tempo médio do commit à versão pronta",
            Cmp(s.AvgCommitToReady?.Ticks ?? 0, prev?.AvgCommitToReady?.Ticks, true), against);

        var insight = SummaryInsights.Headline(s, prev, against);
        _headline.Text = insight.Text;
        _attention.Children.Clear();
        foreach (var a in insight.Attention)
        {
            var t = new TextBlock { Text = "• " + a, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
            t.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            _attention.Children.Add(t);
        }
        for (var i = 0; i < _sparks.Count; i++) DrawSpark(_sparks[i], SummaryInsights.DailySeries(_entries, from, days, i));
        _prevAvailable = prev is not null;
        _compare.IsEnabled = prev is not null;
        _compare.ToolTip = prev is null ? "O histórico ainda não cobre o período anterior." : "Mostra, tracejado, o mesmo número de dias logo antes deste período";
        DrawChart(s);
        _dayGrid.ItemsSource = s.ByDay;
        _dayGrid.Visibility = s.ByDay.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        _dayEmpty.Visibility = s.ByDay.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _dayTotal.Text = s.ByDay.Count == 0 ? "" : $"Total: {s.Commits} commit(s), {s.Generated} gerado(s), {s.Errors} com erro, tempo médio {SummaryCalculator.Format(s.AvgBuild)}";
        ApplyAuthors();
        RefreshReleases();
        RefreshDetail();
        _note.Text = "O histórico é guardado por " + MonitorService.HistoryDays + " dias. Tempos só existem para versões " +
                     "disparadas depois de o app passar a gravar Início e Término; as antigas ficam de fora das médias." +
                     (prev is null ? " A comparação com o período anterior aparece quando o histórico cobre esse período." : "");
        _stamp.Text = $"Atualizado às {DateTime.Now:HH:mm}";
    }
}
