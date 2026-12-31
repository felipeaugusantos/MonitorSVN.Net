using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Threading;
using MonitorSVN.Services;
using static MonitorSVN.UiKit;

namespace MonitorSVN;

/// <summary>
/// Central de avisos: historico de tudo que o app avisou (builds com erro ou demorando, DDL a aplicar, varredura parada,
/// fechamentos), com lido/nao lido e acoes. Os avisos de DDL levam direto para a explicacao do requisito.
/// Cartoes e filtros (gravidade, periodo, busca) combinam; a lista agrupa por dia, tipo ou gravidade e aceita selecao multipla.
/// Gravar so acontece no historico de avisos (lido/nao lido e excluir), sempre com desfazer.
/// </summary>
public sealed class NoticesWindow : Window
{
    // tamanho/posicao e a opcao "marcar como lido ao abrir" lembrados so enquanto o app esta aberto
    private static double s_w, s_h, s_left = double.NaN, s_top;
    private static bool s_markOnOpen = true;
    private static int s_group;

    private const int UndoSeconds = 15;

    private readonly NoticeCenter _center;
    private readonly Action<int> _explainReq;
    private readonly DataGrid _grid = ResumoWindow.NewGrid(double.PositiveInfinity);
    private readonly TextBox _search = new() { Width = 260, Height = 32, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 6),
        ToolTip = "Procura no título e no texto dos avisos (Ctrl+F). Vários termos: todos precisam aparecer. Esc limpa." };
    private readonly ComboBox _sevBox = new() { Height = 32, MinWidth = 160, Margin = new Thickness(8, 0, 0, 6) };
    private readonly ComboBox _periodBox = new() { Height = 32, MinWidth = 130, Margin = new Thickness(8, 0, 0, 6) };
    private readonly ComboBox _groupBox = new() { Height = 32, MinWidth = 150, Margin = new Thickness(8, 0, 0, 6) };
    private readonly Button _clearFilters = new() { Content = "Limpar filtros", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 6), ToolTip = "Volta a mostrar todos os avisos (Ctrl+L)" };
    private readonly TextBlock _counter = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 6) };
    private readonly TextBox _detail = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        Height = double.NaN, VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(8, 6, 8, 6)
    };
    private readonly TextBlock _detailTitle = new() { FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _detailMeta = new() { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    private readonly WrapPanel _reqPanel = new() { Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Button _copy = new() { Content = "Copiar ▾", Height = 28, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _toggle = new() { Content = "Marcar como lido", Height = 28, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _delete = new() { Content = "Excluir", Height = 28, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(24, 0, 0, 0) };
    private readonly Button _next = new() { Content = "Próximo não lido (N)", Height = 28, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 6) };
    private readonly Button _clear = new() { Height = 28, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 6), ToolTip = "Apaga do histórico os avisos já lidos (dá para desfazer)" };
    private readonly Button _older = new() { Content = "Limpar ▾", Height = 28, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 6), ToolTip = "Apaga os avisos lidos ou os mais antigos que X dias (dá para desfazer)" };
    private readonly Button _markAll = new() { Content = "Marcar todos como lidos", Height = 28, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 6) };
    private readonly CheckBox _markOnOpen = new() { Content = "Marcar como lido ao abrir", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 6),
        ToolTip = "Ao selecionar um aviso não lido, ele passa a lido. Desligue para só ler sem marcar." };
    private readonly Button _undo = new() { Content = "Desfazer", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _retention = new() { FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _empty = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center, MaxWidth = 460, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly WrapPanel _cards = new() { Margin = new Thickness(0, 0, 0, 4) };
    private readonly Dictionary<NoticeChip, (Border Box, TextBlock Count)> _cardMap = new();
    private readonly DispatcherTimer _undoTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromMinutes(1) };
    private readonly HashSet<string> _collapsed = new();
    private readonly HashSet<Guid> _known = new();
    private readonly Grid _body = new();
    private readonly Border _listBox = new();
    private readonly Grid _detailPanel = new() { Margin = new Thickness(0, 12, 0, 0) };
    private NoticeChip _chip = NoticeChip.All;
    private List<NoticeItem> _shown = new();
    private Action? _undoAction;
    private int _undoLeft;
    private bool _refreshing;
    private bool _firstRefresh = true;
    private bool _wide;
    private readonly Action _changed;

    public NoticesWindow(Window owner, NoticeCenter center, Action<int> explainReq)
    {
        _center = center;
        _explainReq = explainReq;
        StyleTool(this, "Central de avisos", Math.Min(Math.Max(1140, s_w), SystemParameters.WorkArea.Width - 40), Math.Max(740, s_h), 760, 520);
        if (!double.IsNaN(s_left))
        {
            var work = SystemParameters.WorkArea;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Math.Clamp(s_left, work.Left, Math.Max(work.Left, work.Right - Width));
            Top = Math.Clamp(s_top, work.Top, Math.Max(work.Top, work.Bottom - Height));
        }
        Closing += (_, _) =>
        {
            if (WindowState != WindowState.Normal) return;
            s_w = Width; s_h = Height; s_left = Left; s_top = Top;
        };

        var header = Header("Central de avisos", "Tudo que o Monitor SVN avisou. O ponto azul marca o que ainda não foi lido.");
        BuildCards();

        // ---- filtros: busca, gravidade, periodo, agrupamento
        foreach (var s in new[] { "Todas as gravidades", "✕ Erro", "⚠ Atenção", "ℹ Info" }) _sevBox.Items.Add(s);
        foreach (var s in new[] { "Qualquer data", "Só hoje", "Últimos 7 dias" }) _periodBox.Items.Add(s);
        foreach (var s in new[] { "Agrupar por dia", "Agrupar por tipo", "Agrupar por gravidade", "Sem grupos" }) _groupBox.Items.Add(s);
        _sevBox.SelectedIndex = 0;
        _periodBox.SelectedIndex = 0;
        _groupBox.SelectedIndex = s_group;
        var searchHint = new TextBlock { Text = "Título ou texto", IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 6) };
        searchHint.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _search.TextChanged += (_, _) => searchHint.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var searchHost = new Grid();
        searchHost.Children.Add(_search);
        searchHost.Children.Add(searchHint);
        _counter.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_counter, System.Windows.Automation.AutomationLiveSetting.Polite);
        var filterBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        foreach (UIElement e in new UIElement[] { searchHost, _sevBox, _periodBox, _groupBox, _clearFilters, _counter })
        {
            if (e is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
            filterBar.Children.Add(e);
        }
        foreach (var combo in new[] { _sevBox, _periodBox, _groupBox })
            combo.SelectionChanged += (_, _) => { if (ReferenceEquals(combo, _groupBox)) s_group = _groupBox.SelectedIndex; Refresh(); };
        _clearFilters.Click += (_, _) => ClearFilters();

        // ---- resumo e acoes em lote
        _markOnOpen.IsChecked = s_markOnOpen;
        _markOnOpen.Checked += (_, _) => s_markOnOpen = true;
        _markOnOpen.Unchecked += (_, _) => s_markOnOpen = false;
        _markAll.Click += (_, _) =>
        {
            var ids = _center.Items.Where(i => !i.Read).Select(i => i.Id).ToList();
            _center.MarkAllRead();
            SetStatus($"{ids.Count} aviso(s) marcado(s) como lido(s).", () => _center.MarkMany(ids, false));
        };
        _clear.Click += (_, _) => ClearRead();
        _older.Click += (_, _) => ShowOlderMenu();
        _next.Click += (_, _) => GoToNextUnread();
        var summaryRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6), LastChildFill = true };
        var actionsBar = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Left };
        foreach (UIElement e in new UIElement[] { _next, _markAll, _older, _markOnOpen }) actionsBar.Children.Add(e);
        summaryRow.Children.Add(actionsBar);

        // ---- colunas: ponto de nao lido, quando, tipo, gravidade (etiqueta com simbolo) e aviso com previa
        var dot = new FrameworkElementFactory(typeof(System.Windows.Shapes.Ellipse), "Dot");
        dot.SetValue(FrameworkElement.WidthProperty, 9.0);
        dot.SetValue(FrameworkElement.HeightProperty, 9.0);
        dot.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        dot.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "PrimaryBrush");
        var dotTpl = new DataTemplate { VisualTree = dot };
        var readTrigger = new DataTrigger { Binding = new Binding(nameof(NoticeItem.Read)), Value = true };
        readTrigger.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Hidden, "Dot"));
        dotTpl.Triggers.Add(readTrigger);
        _grid.Columns.Add(new DataGridTemplateColumn { Header = "", CellTemplate = dotTpl, Width = 30, SortMemberPath = nameof(NoticeItem.Read) });
        var whenStyle = new Style(typeof(TextBlock));
        whenStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(nameof(NoticeItem.TimeText))));
        whenStyle.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
        whenStyle.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        _grid.Columns.Add(new DataGridTextColumn { Header = "Quando", Binding = new Binding(nameof(NoticeItem.RelativeText)), Width = 96, ElementStyle = whenStyle });
        var kindStyle = new Style(typeof(TextBlock));
        kindStyle.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
        kindStyle.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        kindStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(nameof(NoticeItem.KindText))));
        _grid.Columns.Add(new DataGridTextColumn { Header = "Tipo", Binding = new Binding(nameof(NoticeItem.KindText)), Width = 118, ElementStyle = kindStyle });

        var pill = new FrameworkElementFactory(typeof(Border), "Pill");
        pill.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        pill.SetValue(Border.PaddingProperty, new Thickness(10, 1, 10, 1));
        pill.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        pill.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        pill.SetResourceReference(Border.BackgroundProperty, "NeutralSoftBrush");
        var pillText = new FrameworkElementFactory(typeof(TextBlock), "Label");
        pillText.SetBinding(TextBlock.TextProperty, new Binding(nameof(NoticeItem.SeverityLabel)));
        pillText.SetValue(TextBlock.FontSizeProperty, 12.5);
        pillText.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        pillText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        pill.AppendChild(pillText);
        var pillTpl = new DataTemplate { VisualTree = pill };
        void Tint(NoticeSeverity sev, string fg, string bg)
        {
            var t = new DataTrigger { Binding = new Binding(nameof(NoticeItem.Severity)), Value = sev };
            t.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(bg), "Pill"));
            t.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension(fg), "Label"));
            pillTpl.Triggers.Add(t);
        }
        Tint(NoticeSeverity.Error, "DangerBrush", "DangerSoftBrush");
        Tint(NoticeSeverity.Warning, "WarningBrush", "WarningSoftBrush");
        _grid.Columns.Add(new DataGridTemplateColumn { Header = "Gravidade", CellTemplate = pillTpl, Width = 116, SortMemberPath = nameof(NoticeItem.Severity) });
        _grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Aviso", Width = new DataGridLength(1, DataGridLengthUnitType.Star), SortMemberPath = nameof(NoticeItem.Title),
            CellTemplate = Template(@"<StackPanel Margin=""0,5"" VerticalAlignment=""Center"">
  <TextBlock Text=""{Binding Title}"" TextWrapping=""Wrap"" ToolTip=""{Binding Title}""/>
  <TextBlock Text=""{Binding PreviewText}"" FontSize=""12.5"" FontWeight=""Normal"" Opacity=""0.85"" TextWrapping=""Wrap"" MaxHeight=""36"" ToolTip=""{Binding PreviewText}""/>
</StackPanel>")
        });
        _grid.RowHeight = double.NaN;
        _grid.GridLinesVisibility = DataGridGridLinesVisibility.None;   // sem as linhas entre os avisos
        ScrollViewer.SetHorizontalScrollBarVisibility(_grid, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(_grid, ScrollBarVisibility.Auto);
        _grid.MinRowHeight = 44;
        _grid.SelectionMode = DataGridSelectionMode.Extended;
        var rowStyle = new Style(typeof(DataGridRow), _grid.RowStyle);   // mantem fundo, hover e selecao do estilo base
        rowStyle.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("TextBrush")));
        var unread = new DataTrigger { Binding = new Binding(nameof(NoticeItem.Read)), Value = false };
        unread.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
        rowStyle.Triggers.Add(unread);
        _grid.RowStyle = rowStyle;
        _grid.VerticalAlignment = VerticalAlignment.Stretch;
        _grid.GroupStyle.Add(BuildGroupStyle());
        _grid.SelectionChanged += (_, _) => OnSelected();

        _search.TextChanged += (_, _) => Refresh();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _search.Text.Length > 0) { _search.Clear(); e.Handled = true; }
        };
        _copy.Click += (_, _) => ShowCopyMenu();
        _toggle.Click += (_, _) => ToggleRead();
        _delete.Click += (_, _) => DeleteSelected();
        _undo.Click += (_, _) => { var a = _undoAction; HideUndo(); a?.Invoke(); SetStatus("Desfeito."); };
        _undoTimer.Tick += (_, _) =>
        {
            if (--_undoLeft <= 0) { HideUndo(); return; }
            _undo.Content = NoticeView.UndoLabel(_undoLeft);
        };
        _clockTimer.Tick += (_, _) => _grid.Items.Refresh();   // "ha 12 min" acompanha o relogio
        _clockTimer.Start();

        _grid.PreviewKeyDown += (_, e) =>
        {
            if (_grid.SelectedItem is not NoticeItem) return;
            if (e.Key == Key.Delete) { DeleteSelected(); e.Handled = true; }
            else if (e.Key == Key.Enter) { ToggleRead(); e.Handled = true; }
        };
        PreviewKeyDown += OnKey;

        // ---- detalhe: titulo, meta e req a esquerda, acoes do aviso a direita
        _detailMeta.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var detailHead = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        actions.Children.Add(_toggle);
        actions.Children.Add(_copy);
        actions.Children.Add(_delete);
        var titles = new StackPanel();
        titles.Children.Add(_detailTitle);
        titles.Children.Add(_detailMeta);
        titles.Children.Add(_reqPanel);
        detailHead.Children.Add(titles);
        detailHead.Children.Add(actions);
        _detail.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        _detailPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _detailPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_detail, 1);
        _detailPanel.Children.Add(detailHead);
        _detailPanel.Children.Add(_detail);

        // ---- rodape
        _status.TextWrapping = TextWrapping.Wrap;
        _retention.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var close = CloseButton(this);
        close.MinWidth = 96;
        close.Width = double.NaN;
        close.VerticalAlignment = VerticalAlignment.Center;
        var footer = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        statusRow.Children.Add(_status);
        statusRow.Children.Add(_undo);
        var footLeft = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        footLeft.Children.Add(statusRow);
        footLeft.Children.Add(_retention);
        Grid.SetColumn(close, 1);
        footer.Children.Add(footLeft);
        footer.Children.Add(close);

        var listArea = new Grid();
        listArea.Children.Add(_grid);
        _empty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        listArea.Children.Add(_empty);
        _listBox.Child = listArea;
        _body.Children.Add(_listBox);
        _body.Children.Add(_detailPanel);
        ApplyLayout(true);

        var root = new Grid { Margin = new Thickness(24, 20, 24, 20) };
        for (var i = 0; i < 6; i++)
            root.RowDefinitions.Add(new RowDefinition { Height = i == 4 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        Grid.SetRow(_cards, 1);
        Grid.SetRow(filterBar, 2);
        Grid.SetRow(summaryRow, 3);
        Grid.SetRow(_body, 4);
        Grid.SetRow(footer, 5);
        root.Children.Add(header);
        root.Children.Add(_cards);
        root.Children.Add(filterBar);
        root.Children.Add(summaryRow);
        root.Children.Add(_body);
        root.Children.Add(footer);
        Content = root;
        SizeChanged += (_, _) => ApplyLayout(false);

        foreach (var (el, name) in new (DependencyObject, string)[]
        {
            (_search, "Buscar avisos"), (_grid, "Avisos"), (_detail, "Texto do aviso selecionado"), (_copy, "Copiar título, texto ou tudo"),
            (_toggle, "Marcar como lido ou não lido"), (_delete, "Excluir aviso"), (_sevBox, "Filtrar por gravidade"), (_periodBox, "Filtrar por período"),
            (_groupBox, "Agrupar avisos"), (_clearFilters, "Limpar filtros"), (_next, "Ir para o próximo aviso não lido"),
            (_clear, "Limpar avisos lidos"), (_older, "Limpar avisos lidos ou antigos"), (_markAll, "Marcar todos como lidos"), (_markOnOpen, "Marcar como lido ao abrir"), (_undo, "Desfazer"),
        })
            System.Windows.Automation.AutomationProperties.SetName(el, name);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_status, System.Windows.Automation.AutomationLiveSetting.Polite);

        _changed = () => Dispatcher.BeginInvoke(Refresh);
        _center.Changed += _changed;
        Closed += (_, _) => { _center.Changed -= _changed; _undoTimer.Stop(); _clockTimer.Stop(); };
        Loaded += (_, _) => { Refresh(); SetStatus(""); };
    }

    // ------------------------------------------------------------ pecas

    private static DataTemplate Template(string inner) =>
        (DataTemplate)XamlReader.Parse(
            @"<DataTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"" xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"">" + inner + "</DataTemplate>");

    /// <summary>Grupo recolhivel, com a contagem e "Marcar o grupo como lido".</summary>
    private GroupStyle BuildGroupStyle()
    {
        var exp = new FrameworkElementFactory(typeof(Expander));
        exp.SetBinding(HeaderedContentControl.HeaderProperty, new Binding());
        exp.SetValue(Expander.IsExpandedProperty, true);
        exp.SetValue(HeaderedContentControl.HeaderTemplateProperty, Template(
            @"<DockPanel LastChildFill=""True"">
  <Button DockPanel.Dock=""Right"" Content=""Marcar o grupo como lido"" Padding=""10,0"" Height=""24"" MinHeight=""0"" FontWeight=""Normal"" Margin=""0,0,8,0""/>
  <TextBlock Text=""{Binding Name}"" FontWeight=""SemiBold"" Foreground=""{DynamicResource TextMutedBrush}"" VerticalAlignment=""Center""/>
</DockPanel>"));
        exp.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
        exp.AddHandler(FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) =>
        {
            if (s is Expander x && x.Header is CollectionViewGroup g && g.Name is string name)
                x.IsExpanded = !_collapsed.Contains(NoticeView.KeyOfLabel(name));
        }));
        RoutedEventHandler toggled = (s, _) =>
        {
            if (s is not Expander x || x.Header is not CollectionViewGroup { Name: string name }) return;
            var key = NoticeView.KeyOfLabel(name);
            if (x.IsExpanded) _collapsed.Remove(key); else _collapsed.Add(key);
        };
        exp.AddHandler(Expander.ExpandedEvent, toggled);
        exp.AddHandler(Expander.CollapsedEvent, toggled);
        exp.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, e) =>
        {
            if (e.OriginalSource is not Button { DataContext: CollectionViewGroup g }) return;
            e.Handled = true;
            var ids = g.Items.OfType<NoticeItem>().Where(i => !i.Read).Select(i => i.Id).ToList();
            if (ids.Count == 0) { SetStatus("Todos os avisos desse grupo já estão lidos."); return; }
            _center.MarkMany(ids, true);
            SetStatus($"{ids.Count} aviso(s) do grupo marcado(s) como lido(s).", () => _center.MarkMany(ids, false));
        }));
        var style = new Style(typeof(GroupItem));
        style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(GroupItem)) { VisualTree = exp }));
        return new GroupStyle { ContainerStyle = style };
    }

    /// <summary>Janela larga: lista e detalhe lado a lado; senao, um sobre o outro.</summary>
    private void ApplyLayout(bool force)
    {
        var wide = ActualWidth >= 1080;
        if (!force && wide == _wide) return;
        _wide = wide;
        _body.RowDefinitions.Clear();
        _body.ColumnDefinitions.Clear();
        if (wide)
        {
            _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5, GridUnitType.Star), MinWidth = 520 });
            _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4, GridUnitType.Star), MinWidth = 340 });
            Grid.SetRow(_listBox, 0); Grid.SetColumn(_listBox, 0);
            Grid.SetRow(_detailPanel, 0); Grid.SetColumn(_detailPanel, 1);
            _detailPanel.Margin = new Thickness(14, 0, 0, 0);
        }
        else
        {
            _body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star), MinHeight = 120 });
            _body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 150 });
            Grid.SetRow(_listBox, 0); Grid.SetColumn(_listBox, 0);
            Grid.SetRow(_detailPanel, 1); Grid.SetColumn(_detailPanel, 0);
            _detailPanel.Margin = new Thickness(0, 12, 0, 0);
        }
    }

    /// <summary>Cartoes de filtro com contagem; clicar filtra, clicar de novo mostra todos.</summary>
    private void BuildCards()
    {
        foreach (var chip in Enum.GetValues<NoticeChip>())
        {
            var count = new TextBlock { FontSize = 20, FontWeight = FontWeights.SemiBold, Text = "0" };
            var brush = chip switch { NoticeChip.Errors => "DangerBrush", NoticeChip.Unread => "PrimaryBrush", _ => "TextBrush" };
            count.SetResourceReference(TextBlock.ForegroundProperty, brush);
            var text = new TextBlock { Text = NoticeFilter.Label(chip), FontSize = 12.5 };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            var inner = new StackPanel();
            inner.Children.Add(count);
            inner.Children.Add(text);
            var box = new Border
            {
                Child = inner, Padding = new Thickness(14, 6, 14, 6), MinWidth = 112, Margin = new Thickness(0, 0, 8, 8), CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1), Cursor = Cursors.Hand, Focusable = true,
                ToolTip = chip == NoticeChip.All ? "Mostrar todos os avisos" : $"Mostrar só: {NoticeFilter.Label(chip)}",
            };
            box.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            box.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
            var c = chip;
            void Pick() { _chip = _chip == c ? NoticeChip.All : c; Refresh(); }
            box.MouseLeftButtonUp += (_, _) => Pick();
            box.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { Pick(); e.Handled = true; } };
            _cardMap[chip] = (box, count);
            _cards.Children.Add(box);
        }
    }

    private void UpdateCards()
    {
        var all = _center.Items;
        foreach (var (chip, (box, count)) in _cardMap)
        {
            var n = all.Count(i => NoticeFilter.Matches(i, chip));
            count.Text = n.ToString("N0");
            var on = _chip == chip;
            box.SetResourceReference(Border.BorderBrushProperty, on ? "PrimaryBrush" : "BorderBrush");
            box.BorderThickness = new Thickness(on ? 2 : 1);
            box.Opacity = n == 0 && chip != NoticeChip.All ? 0.55 : 1;
            box.SetResourceReference(Border.BackgroundProperty, on ? "PrimarySoftBrush" : "SurfaceBrush");
            ((TextBlock)((StackPanel)box.Child).Children[1]).Text = (on ? "✓ " : "") + NoticeFilter.Label(chip);
            System.Windows.Automation.AutomationProperties.SetName(box, $"Filtro {NoticeFilter.Label(chip)}: {n}{(on ? " (ativo)" : "")}");
        }
    }

    // ------------------------------------------------------------ estado e acoes

    private NoticeQuery Query() => new(_chip,
        _sevBox.SelectedIndex switch { 1 => NoticeSeverity.Error, 2 => NoticeSeverity.Warning, 3 => NoticeSeverity.Info, _ => null },
        _periodBox.SelectedIndex switch { 1 => NoticePeriod.Today, 2 => NoticePeriod.Week, _ => NoticePeriod.All },
        _search.Text);

    private NoticeGroup Group => (NoticeGroup)Math.Clamp(_groupBox.SelectedIndex, 0, 3);

    private List<NoticeItem> Selected() => _grid.SelectedItems.OfType<NoticeItem>().ToList();

    private void ClearFilters()
    {
        _chip = NoticeChip.All;
        _sevBox.SelectedIndex = 0;
        _periodBox.SelectedIndex = 0;
        _search.Clear();
        Refresh();
    }

    private void SetStatus(string text, Action? undo = null)
    {
        _status.Text = text;
        HideUndo();
        if (undo is null) return;
        _undoAction = undo;
        _undoLeft = UndoSeconds;
        _undo.Content = NoticeView.UndoLabel(_undoLeft);
        _undo.Visibility = Visibility.Visible;
        _undoTimer.Start();
    }

    private void HideUndo()
    {
        _undoTimer.Stop();
        _undo.Visibility = Visibility.Collapsed;
        _undoAction = null;
    }

    private void ToggleRead()
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        var makeRead = sel.Any(i => !i.Read);   // algum nao lido: marca todos como lidos; senao, volta a nao lidos
        var ids = sel.Select(i => i.Id).ToList();
        var changed = sel.Where(i => i.Read != makeRead).Select(i => i.Id).ToList();
        _center.MarkMany(ids, makeRead);
        Reselect(ids);
        SetStatus(makeRead ? $"{changed.Count} aviso(s) marcado(s) como lido(s)." : $"{changed.Count} aviso(s) marcado(s) como não lido(s).",
            () => _center.MarkMany(changed, !makeRead));
    }

    private void DeleteSelected()
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        var taken = _center.TakeMany(sel.Select(i => i.Id));
        if (taken.Count > 0) SetStatus(taken.Count == 1 ? "Aviso excluído." : $"{taken.Count} avisos excluídos.", () => _center.Restore(taken));
    }

    private void ClearRead()
    {
        var n = _center.ReadCount;
        if (n == 0) { SetStatus("Não há avisos lidos para limpar."); return; }
        if (n > 20 && !MessageDialog.Confirm(this, "Limpar lidos", $"Apagar {n} avisos já lidos? Dá para desfazer por {UndoSeconds} s.")) return;
        var removed = _center.TakeRead();
        SetStatus($"{removed.Count} aviso(s) lido(s) apagado(s).", () => _center.Restore(removed));
    }

    private void ShowOlderMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _older, Placement = PlacementMode.Bottom };
        var readItem = new MenuItem { Header = _clear.Content, IsEnabled = _clear.IsEnabled };   // _clear fica fora da tela, com o texto e o estado
        readItem.Click += (_, _) => ClearRead();
        menu.Items.Add(readItem);
        menu.Items.Add(new Separator());
        foreach (var days in new[] { 1, 3, 7, 15 })
        {
            var d = days;
            var mi = new MenuItem { Header = d == 1 ? "Mais antigos que 1 dia" : $"Mais antigos que {d} dias" };
            mi.Click += (_, _) =>
            {
                var cutoff = DateTime.Now.AddDays(-d);
                var count = _center.Items.Count(i => i.Time < cutoff);
                if (count == 0) { SetStatus($"Nenhum aviso com mais de {d} dia(s)."); return; }
                if (count > 20 && !MessageDialog.Confirm(this, "Limpar antigos", $"Apagar {count} avisos com mais de {d} dia(s)? Dá para desfazer por {UndoSeconds} s.")) return;
                var removed = _center.TakeOlderThan(cutoff);
                SetStatus($"{removed.Count} aviso(s) antigo(s) apagado(s).", () => _center.Restore(removed));
            };
            menu.Items.Add(mi);
        }
        menu.IsOpen = true;
    }

    private void ShowCopyMenu()
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        var menu = new ContextMenu { PlacementTarget = _copy, Placement = PlacementMode.Bottom };
        void Add(string header, Func<NoticeItem, string> pick, string done)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) =>
            {
                var sep = Environment.NewLine + Environment.NewLine;
                try { Clipboard.SetText(string.Join(sep, sel.Select(pick))); SetStatus(done); }
                catch (System.Runtime.InteropServices.COMException) { SetStatus("Não foi possível acessar a área de transferência."); }
            };
            menu.Items.Add(mi);
        }
        Add("Copiar título", n => n.Title, "Título copiado.");
        Add("Copiar texto", n => n.Text, "Texto copiado.");
        Add("Copiar tudo (título, tipo, hora e texto)", NoticeView.CopyAll, "Aviso copiado.");
        menu.IsOpen = true;
    }

    private void GoToNextUnread()
    {
        var current = _grid.SelectedItem is NoticeItem c && Selected().Count == 1 ? c.Id : (Guid?)null;
        if (NoticeView.NextUnread(_shown, current) is not { } next) { SetStatus("Não há avisos não lidos nesta lista."); return; }
        _grid.SelectedItems.Clear();
        _grid.SelectedItem = next;
        _grid.ScrollIntoView(next);
        _grid.Focus();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (ctrl && e.Key == Key.F) { _search.Focus(); _search.SelectAll(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.L) { ClearFilters(); e.Handled = true; return; }
        if (e.Key == Key.F6)
        {
            if (_detail.IsKeyboardFocused) _grid.Focus(); else _detail.Focus();
            e.Handled = true;
            return;
        }
        var typing = Keyboard.FocusedElement is TextBox { IsReadOnly: false } or ComboBox;
        if (typing || Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key == Key.N) { GoToNextUnread(); e.Handled = true; }
        else if (e.Key == Key.M && _grid.SelectedItem is not null) { ToggleRead(); e.Handled = true; }
    }

    private void Refresh()
    {
        _refreshing = true;
        try
        {
            var keep = Selected().Select(i => i.Id).ToHashSet();
            var all = _center.Items;
            var q = Query();
            var today = DateTime.Today;
            _shown = all.Where(i => NoticeView.Matches(i, q, today)).ToList();

            // texto dos grupos (com a contagem) so para exibir; "Sem grupos" nao agrupa
            var group = Group;
            foreach (var g in _shown.GroupBy(i => NoticeView.GroupKey(i, group, today)))
            {
                var label = NoticeView.GroupLabel(g.Key, g.Count(), g.Count(i => !i.Read));
                foreach (var i in g) i.GroupText = label;
            }
            var view = new ListCollectionView(_shown);
            if (group != NoticeGroup.None) view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(NoticeItem.GroupText)));
            _grid.ItemsSource = view;
            foreach (var item in _shown.Where(i => keep.Contains(i.Id))) _grid.SelectedItems.Add(item);
        }
        finally { _refreshing = false; }
        OnSelected();

        var allItems = _center.Items;
        UpdateCards();
        var read = _center.ReadCount;
        _clear.Content = read > 0 ? $"Limpar lidos ({read})" : "Limpar lidos";
        _clear.IsEnabled = read > 0;
        _markAll.IsEnabled = _center.Unread > 0;
        _next.IsEnabled = _shown.Any(i => !i.Read);
        _older.IsEnabled = allItems.Count > 0;
        _clearFilters.IsEnabled = NoticeView.IsActive(Query());
        var last = NoticeView.LastText(allItems);
        _counter.Text = NoticeView.CountText(_shown.Count, allItems.Count) + (last.Length > 0 ? " · " + last : "");
        _retention.Text = NoticeView.RetentionText(allItems.Count);
        Title = NoticeView.WindowTitle(_center.Unread);
        _empty.Text = NoticeView.EmptyText(allItems.Count > 0, NoticeView.IsActive(Query()));
        _empty.Visibility = _shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // avisos que chegaram com a janela aberta
        var fresh = allItems.Count(i => !_known.Contains(i.Id));
        if (!_firstRefresh && fresh > 0) SetStatus(NoticeView.NewText(fresh));
        _known.Clear();
        foreach (var i in allItems) _known.Add(i.Id);
        _firstRefresh = false;
    }

    private void Reselect(IEnumerable<Guid> ids)
    {
        var set = ids.ToHashSet();
        _refreshing = true;   // refazer a selecao nao conta como "abrir" o aviso
        try
        {
            _grid.SelectedItems.Clear();
            foreach (var item in _shown.Where(i => set.Contains(i.Id))) _grid.SelectedItems.Add(item);
        }
        finally { _refreshing = false; }
        OnSelected();
    }

    private void OnSelected()
    {
        var sel = Selected();
        _reqPanel.Children.Clear();
        _reqPanel.Visibility = Visibility.Collapsed;
        if (sel.Count > 1)
        {
            _detail.Text = string.Join(Environment.NewLine, sel.Select(n => $"• {n.SeverityText} · {n.KindText} · {n.Title}"));
            _detailTitle.Text = NoticeView.SelectionText(sel.Count);
            _detailMeta.Text = $"{sel.Count(n => !n.Read)} não lido(s) · use os botões abaixo para todos de uma vez";
        }
        else
        {
            var n = sel.FirstOrDefault();
            _detail.Text = n is null ? "" : n.Text;
            _detailTitle.Text = n is null ? "Selecione um aviso" : n.Title;
            if (n is null) _detail.Text = "O texto completo do aviso aparece aqui. Clique em um aviso da lista; Ctrl ou Shift para escolher vários.";
            _detailMeta.Text = n is null ? "" : $"{n.KindText} · {n.SeverityText} · {n.Time:dd/MM/yyyy HH:mm}";
            if (n is { Kind: NoticeKind.Ddl } && n.Reqs() is { Count: > 0 } reqs)
            {
                foreach (var r in reqs)
                {
                    var req = r;
                    var b = new Button { Content = $"Explicar req {req}", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 4) };
                    if (_reqPanel.Children.Count == 0) b.SetResourceReference(StyleProperty, "PrimaryButton");   // so o primeiro em destaque
                    System.Windows.Automation.AutomationProperties.SetName(b, $"Explicar o requisito {req}");
                    b.Click += (_, _) => _explainReq(req);
                    _reqPanel.Children.Add(b);
                }
                _reqPanel.Visibility = Visibility.Visible;
            }
            // abrir um aviso nao lido ja conta como lido (so se a opcao estiver ligada e a selecao foi do usuario)
            if (n is { Read: false } && !_refreshing && _markOnOpen.IsChecked == true)
            {
                var id = n.Id;
                Dispatcher.BeginInvoke(() => _center.MarkRead(id));
            }
        }
        var has = sel.Count > 0;
        _copy.IsEnabled = _toggle.IsEnabled = _delete.IsEnabled = has;
        _toggle.Content = sel.Any(i => !i.Read) || sel.Count == 0 ? "Marcar como lido" : "Marcar como não lido";
        _delete.Content = sel.Count > 1 ? $"Excluir ({sel.Count})" : "Excluir";
    }
}
