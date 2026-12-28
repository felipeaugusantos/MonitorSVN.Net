using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using MonitorSVN.Services;
using static MonitorSVN.UiKit;

namespace MonitorSVN;

/// <summary>
/// Central de avisos: historico de tudo que o app avisou (builds com erro ou demorando, DDL a aplicar, varredura parada,
/// fechamentos), com lido/nao lido e acoes. Os avisos de DDL levam direto para a explicacao do requisito.
/// Cartoes filtram por tipo, a busca procura no titulo e no texto e a lista agrupa por dia.
/// </summary>
public sealed class NoticesWindow : Window
{
    private readonly NoticeCenter _center;
    private readonly Action<int> _explainReq;
    private readonly DataGrid _grid = ResumoWindow.NewGrid(double.PositiveInfinity);
    private readonly TextBox _search = new() { Width = 280, Height = 30, VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "Procura no título e no texto dos avisos (Ctrl+F). Vários termos: todos precisam aparecer. Esc limpa." };
    private readonly TextBox _detail = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Height = double.NaN, VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(8, 6, 8, 6)
    };
    private readonly TextBlock _detailTitle = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _detailMeta = new() { FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
    private readonly Button _copy = new() { Content = "Copiar texto", Height = 30, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _toggle = new() { Content = "Marcar como lido", Height = 30, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _delete = new() { Content = "Excluir", Height = 30, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _explain = new() { Content = "Explicar req ▾", Height = 30, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Button _clear = new() { Height = 30, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0), ToolTip = "Apaga do histórico os avisos já lidos (dá para desfazer por 10 s)" };
    private readonly Button _markAll = new() { Content = "Marcar todos como lidos", Height = 30, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _undo = new() { Content = "Desfazer", Height = 26, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _empty = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center, MaxWidth = 460, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly StackPanel _cards = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
    private readonly Dictionary<NoticeChip, (Border Box, TextBlock Count)> _cardMap = new();
    private readonly DispatcherTimer _undoTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private NoticeChip _chip = NoticeChip.All;
    private List<NoticeItem> _shown = new();
    private Action? _undoAction;
    private readonly Action _changed;

    public NoticesWindow(Window owner, NoticeCenter center, Action<int> explainReq)
    {
        _center = center;
        _explainReq = explainReq;
        UiKit.StyleTool(this, "Central de avisos", 1000, 740, 760, 520);

        var header = Header("Central de avisos", "Tudo que o Monitor SVN avisou, guardado por 30 dias. O ponto azul marca o que ainda não foi lido.");
        BuildCards();

        _markAll.Click += (_, _) => _center.MarkAllRead();
        _clear.Click += (_, _) =>
        {
            var removed = _center.TakeRead();
            if (removed.Count == 0) { SetStatus("Não há avisos lidos para limpar."); return; }
            SetStatus($"{removed.Count} aviso(s) lido(s) apagado(s).", () => _center.Restore(removed));
        };
        var searchLbl = new TextBlock { Text = "Buscar", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        searchLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = false };
        var barRight = new StackPanel { Orientation = Orientation.Horizontal };
        barRight.Children.Add(_markAll);
        barRight.Children.Add(_clear);
        DockPanel.SetDock(barRight, Dock.Right);
        var barLeft = new StackPanel { Orientation = Orientation.Horizontal };
        barLeft.Children.Add(searchLbl);
        barLeft.Children.Add(_search);
        bar.Children.Add(barRight);
        bar.Children.Add(barLeft);

        // colunas: ponto de nao lido, hora, tipo, gravidade (etiqueta) e o titulo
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
        ResumoWindow.AddColumn(_grid, "Hora", nameof(NoticeItem.HourText), 64);
        ResumoWindow.AddColumn(_grid, "Tipo", nameof(NoticeItem.KindText), 100);

        var pill = new FrameworkElementFactory(typeof(Border), "Pill");
        pill.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        pill.SetValue(Border.PaddingProperty, new Thickness(10, 1, 10, 1));
        pill.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        pill.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        pill.SetResourceReference(Border.BackgroundProperty, "NeutralSoftBrush");
        var pillText = new FrameworkElementFactory(typeof(TextBlock), "Label");
        pillText.SetBinding(TextBlock.TextProperty, new Binding(nameof(NoticeItem.SeverityText)));
        pillText.SetValue(TextBlock.FontSizeProperty, 11.5);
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
        _grid.Columns.Add(new DataGridTemplateColumn { Header = "Gravidade", CellTemplate = pillTpl, Width = 110, SortMemberPath = nameof(NoticeItem.Severity) });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Aviso", Binding = new Binding(nameof(NoticeItem.Title)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        var rowStyle = new Style(typeof(DataGridRow));
        var unread = new DataTrigger { Binding = new Binding(nameof(NoticeItem.Read)), Value = false };
        unread.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
        rowStyle.Triggers.Add(unread);
        _grid.RowStyle = rowStyle;
        _grid.VerticalAlignment = VerticalAlignment.Stretch;
        // dias agrupados: o titulo do grupo mostra "Hoje (3)"
        var groupHeader = new FrameworkElementFactory(typeof(TextBlock));
        groupHeader.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        groupHeader.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 4, 0, 4));
        groupHeader.SetBinding(TextBlock.TextProperty, new Binding("Name") { StringFormat = "{0}" });
        groupHeader.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _grid.GroupStyle.Add(new GroupStyle { HeaderTemplate = new DataTemplate { VisualTree = groupHeader } });
        _grid.SelectionChanged += (_, _) => OnSelected();

        _search.TextChanged += (_, _) => Refresh();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _search.Text.Length > 0) { _search.Clear(); e.Handled = true; }
        };
        _copy.Click += (_, _) =>
        {
            if (_grid.SelectedItem is not NoticeItem n) return;
            try { Clipboard.SetText(n.Title + Environment.NewLine + n.Text); SetStatus("Texto copiado."); }
            catch (System.Runtime.InteropServices.COMException) { SetStatus("Não foi possível acessar a área de transferência."); }
        };
        _toggle.Click += (_, _) => ToggleRead();
        _delete.Click += (_, _) => DeleteSelected();
        _explain.Click += (_, _) => ShowReqMenu();
        _explain.SetResourceReference(StyleProperty, "PrimaryButton");
        _undo.Click += (_, _) => { var a = _undoAction; HideUndo(); a?.Invoke(); SetStatus("Desfeito."); };
        _undoTimer.Tick += (_, _) => HideUndo();

        _grid.PreviewKeyDown += (_, e) =>
        {
            if (_grid.SelectedItem is not NoticeItem) return;
            if (e.Key == Key.Delete) { DeleteSelected(); e.Handled = true; }
            else if (e.Key == Key.Enter) { ToggleRead(); e.Handled = true; }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { _search.Focus(); _search.SelectAll(); e.Handled = true; }
        };

        // detalhe: titulo e meta a esquerda, acoes do aviso a direita
        _detailMeta.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var detailHead = new DockPanel { Margin = new Thickness(0, 0, 0, 6), LastChildFill = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        actions.Children.Add(_explain);
        actions.Children.Add(_toggle);
        actions.Children.Add(_copy);
        actions.Children.Add(_delete);
        DockPanel.SetDock(actions, Dock.Right);
        var titles = new StackPanel();
        titles.Children.Add(_detailTitle);
        titles.Children.Add(_detailMeta);
        detailHead.Children.Add(actions);
        detailHead.Children.Add(titles);
        _detail.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        var detailPanel = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        detailPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        detailPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_detail, 1);
        detailPanel.Children.Add(detailHead);
        detailPanel.Children.Add(_detail);

        _status.TextWrapping = TextWrapping.Wrap;
        var close = CloseButton(this);
        var footer = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        statusRow.Children.Add(_status);
        statusRow.Children.Add(_undo);
        Grid.SetColumn(close, 1);
        footer.Children.Add(statusRow);
        footer.Children.Add(close);

        var listArea = new Grid();
        listArea.Children.Add(_grid);
        _empty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        listArea.Children.Add(_empty);

        var root = new Grid { Margin = new Thickness(24, 20, 24, 20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                                // 0 titulo
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                                // 1 cartoes
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                                // 2 busca e lote
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star), MinHeight = 120 });         // 3 lista
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 150 });         // 4 detalhe
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                                // 5 rodape
        Grid.SetRow(_cards, 1);
        Grid.SetRow(bar, 2);
        Grid.SetRow(listArea, 3);
        Grid.SetRow(detailPanel, 4);
        Grid.SetRow(footer, 5);
        root.Children.Add(header);
        root.Children.Add(_cards);
        root.Children.Add(bar);
        root.Children.Add(listArea);
        root.Children.Add(detailPanel);
        root.Children.Add(footer);
        Content = root;

        foreach (var (el, name) in new (DependencyObject, string)[]
        {
            (_search, "Buscar avisos"), (_grid, "Avisos"), (_detail, "Texto do aviso selecionado"), (_copy, "Copiar texto do aviso"),
            (_toggle, "Marcar como lido ou não lido"), (_delete, "Excluir aviso"), (_explain, "Explicar o requisito do aviso"),
            (_clear, "Limpar avisos lidos"), (_markAll, "Marcar todos como lidos"), (_undo, "Desfazer"),
        })
            System.Windows.Automation.AutomationProperties.SetName(el, name);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_status, System.Windows.Automation.AutomationLiveSetting.Polite);

        _changed = () => Dispatcher.BeginInvoke(Refresh);
        _center.Changed += _changed;
        Closed += (_, _) => { _center.Changed -= _changed; _undoTimer.Stop(); };
        Loaded += (_, _) => { Refresh(); SetStatus(""); };
    }

    /// <summary>Cartoes de filtro com contagem; clicar filtra, clicar de novo mostra todos.</summary>
    private void BuildCards()
    {
        foreach (var chip in Enum.GetValues<NoticeChip>())
        {
            var count = new TextBlock { FontSize = 20, FontWeight = FontWeights.SemiBold, Text = "0" };
            var brush = chip switch { NoticeChip.Errors => "DangerBrush", NoticeChip.Unread => "PrimaryBrush", _ => "TextBrush" };
            count.SetResourceReference(TextBlock.ForegroundProperty, brush);
            var text = new TextBlock { Text = NoticeFilter.Label(chip), FontSize = 11 };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            var inner = new StackPanel();
            inner.Children.Add(count);
            inner.Children.Add(text);
            var box = new Border
            {
                Child = inner, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), CornerRadius = new CornerRadius(6),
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
            System.Windows.Automation.AutomationProperties.SetName(box, $"Filtro {NoticeFilter.Label(chip)}: {n}{(on ? " (ativo)" : "")}");
        }
    }

    private void SetStatus(string text, Action? undo = null)
    {
        _status.Text = text;
        HideUndo();
        if (undo is null) return;
        _undoAction = undo;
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
        if (_grid.SelectedItem is not NoticeItem n) return;
        var id = n.Id;
        _center.MarkRead(id, !n.Read);
        Reselect(id);
    }

    private void DeleteSelected()
    {
        if (_grid.SelectedItem is not NoticeItem n) return;
        var taken = _center.Take(n.Id);
        if (taken is not null) SetStatus("Aviso excluído.", () => _center.Restore([taken]));
    }

    private void Refresh()
    {
        var keep = (_grid.SelectedItem as NoticeItem)?.Id;
        var all = _center.Items;
        _shown = all.Where(i => NoticeFilter.Matches(i, _chip) && NoticeFilter.MatchesSearch(i, _search.Text)).ToList();
        var view = new ListCollectionView(_shown);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(NoticeItem.DayText)));
        _grid.ItemsSource = view;
        if (keep is { } id) _grid.SelectedItem = _shown.FirstOrDefault(i => i.Id == id);
        if (_grid.SelectedItem is null) OnSelected();
        UpdateCards();
        var read = _center.ReadCount;
        _clear.Content = read > 0 ? $"Limpar lidos ({read})" : "Limpar lidos";
        _clear.IsEnabled = read > 0;
        _markAll.IsEnabled = _center.Unread > 0;
        if (_shown.Count == 0)
        {
            _empty.Text = all.Count == 0
                ? "Nenhum aviso ainda.\nOs avisos de erro, demora, DDL e fechamento aparecem aqui."
                : "Nenhum aviso com esse filtro ou busca.\nClique no cartão ativo ou limpe a busca para ver todos.";
        }
        _empty.Visibility = _shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Reselect(Guid id) => _grid.SelectedItem = _shown.FirstOrDefault(i => i.Id == id);

    private void OnSelected()
    {
        var n = _grid.SelectedItem as NoticeItem;
        _detail.Text = n is null ? "" : n.Text;
        _detailTitle.Text = n is null ? "Selecione um aviso" : n.Title;
        _detailMeta.Text = n is null ? "" : $"{n.KindText} · {n.SeverityText} · {n.Time:dd/MM/yyyy HH:mm}";
        var has = n is not null;
        _copy.IsEnabled = _toggle.IsEnabled = _delete.IsEnabled = has;
        _toggle.Content = n is { Read: false } ? "Marcar como lido" : "Marcar como não lido";
        _explain.Visibility = n is not null && n.Kind == NoticeKind.Ddl && n.Reqs().Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        // abrir um aviso nao lido ja conta como lido
        if (n is { Read: false }) { var id = n.Id; Dispatcher.BeginInvoke(() => _center.MarkRead(id)); }
    }

    private void ShowReqMenu()
    {
        if (_grid.SelectedItem is not NoticeItem n) return;
        var reqs = n.Reqs();
        if (reqs.Count == 1) { _explainReq(reqs[0]); return; }
        var menu = new ContextMenu { PlacementTarget = _explain, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var r in reqs)
        {
            var item = new MenuItem { Header = $"Explicar req {r}" };
            var req = r;
            item.Click += (_, _) => _explainReq(req);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }
}
