using System.Windows;
using System.Windows.Controls;
using MonitorSVN.Services;

namespace MonitorSVN;

/// <summary>
/// Central de avisos: historico de tudo que o app avisou (builds com erro ou demorando, DDL a aplicar, varredura parada,
/// fechamentos), com lido/nao lido e acoes. Os avisos de DDL levam direto para a explicacao do requisito.
/// </summary>
public sealed class NoticesWindow : Window
{
    private readonly NoticeCenter _center;
    private readonly Action<int> _explainReq;
    private readonly CheckBox _onlyUnread = new() { Content = "Só não lidos", VerticalAlignment = VerticalAlignment.Center };
    private readonly DataGrid _grid = ResumoWindow.NewGrid(double.PositiveInfinity);
    private readonly TextBox _detail = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Height = 150, VerticalContentAlignment = VerticalAlignment.Top
    };
    private readonly Button _copy = new() { Content = "Copiar texto", Height = 32, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _toggle = new() { Content = "Marcar como lido", Height = 32, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _delete = new() { Content = "Excluir", Height = 32, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _explain = new() { Content = "Explicar req ▾", Height = 32, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Action _changed;

    public NoticesWindow(Window owner, NoticeCenter center, Action<int> explainReq)
    {
        _center = center;
        _explainReq = explainReq;
        Title = "Central de avisos";
        Width = 1000;
        Height = 740;
        MinWidth = 760;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "SurfaceBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        ThemeManager.Attach(this);

        var title = new TextBlock { Text = "Central de avisos", FontSize = 22, FontWeight = FontWeights.SemiBold };
        var sub = new TextBlock { Text = "Tudo que o Monitor SVN avisou, guardado por 30 dias. Em negrito, o que ainda não foi lido.", Margin = new Thickness(0, 2, 0, 0) };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        header.Children.Add(title);
        header.Children.Add(sub);

        var markAll = new Button { Content = "Marcar todos como lidos", Height = 32, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(12, 0, 8, 0) };
        var clear = new Button { Content = "Limpar lidos", Height = 32, Padding = new Thickness(14, 0, 14, 0),
                                 ToolTip = "Apaga do histórico os avisos já lidos" };
        markAll.Click += (_, _) => _center.MarkAllRead();
        clear.Click += (_, _) =>
        {
            var n = _center.ClearRead();
            SetStatus(n == 0 ? "Não há avisos lidos para limpar." : $"{n} aviso(s) lido(s) apagado(s).");
        };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        bar.Children.Add(_onlyUnread);
        bar.Children.Add(markAll);
        bar.Children.Add(clear);

        ResumoWindow.AddColumn(_grid, "Quando", nameof(NoticeItem.TimeText), 110);
        ResumoWindow.AddColumn(_grid, "Tipo", nameof(NoticeItem.KindText), 100);
        ResumoWindow.AddColumn(_grid, "Gravidade", nameof(NoticeItem.SeverityText), 100);
        _grid.Columns.Add(new DataGridTextColumn { Header = "Aviso", Binding = new System.Windows.Data.Binding(nameof(NoticeItem.Title)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        var rowStyle = new Style(typeof(DataGridRow));
        var unread = new DataTrigger { Binding = new System.Windows.Data.Binding(nameof(NoticeItem.Read)), Value = false };
        unread.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
        rowStyle.Triggers.Add(unread);
        _grid.RowStyle = rowStyle;
        _grid.VerticalAlignment = VerticalAlignment.Stretch;
        _grid.SelectionChanged += (_, _) => OnSelected();

        _onlyUnread.Click += (_, _) => Refresh();
        _copy.Click += (_, _) =>
        {
            if (_grid.SelectedItem is not NoticeItem n) return;
            try { Clipboard.SetText(n.Title + Environment.NewLine + n.Text); SetStatus("Texto copiado."); }
            catch (System.Runtime.InteropServices.COMException) { SetStatus("Não foi possível acessar a área de transferência."); }
        };
        _toggle.Click += (_, _) =>
        {
            if (_grid.SelectedItem is not NoticeItem n) return;
            var id = n.Id;
            _center.MarkRead(id, !n.Read);
            Reselect(id);
        };
        _delete.Click += (_, _) => { if (_grid.SelectedItem is NoticeItem n) _center.Remove(n.Id); };
        _explain.Click += (_, _) => ShowReqMenu();

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        actions.Children.Add(_explain);
        actions.Children.Add(_toggle);
        actions.Children.Add(_copy);
        actions.Children.Add(_delete);

        var close = new Button { Content = "Fechar", Width = 90, Height = 34, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => Close();
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var footer = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(close, 1);
        footer.Children.Add(_status);
        footer.Children.Add(close);

        var detailPanel = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        detailPanel.Children.Add(new TextBlock { Text = "Detalhe", FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 0, 4), Opacity = 0.75 });
        detailPanel.Children.Add(_detail);
        detailPanel.Children.Add(actions);

        var root = new Grid { Margin = new Thickness(24, 20, 24, 20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(bar, 1);
        Grid.SetRow(_grid, 2);
        Grid.SetRow(detailPanel, 3);
        Grid.SetRow(footer, 4);
        root.Children.Add(header);
        root.Children.Add(bar);
        root.Children.Add(_grid);
        root.Children.Add(detailPanel);
        root.Children.Add(footer);
        Content = root;

        _changed = () => Dispatcher.BeginInvoke(Refresh);
        _center.Changed += _changed;
        Closed += (_, _) => _center.Changed -= _changed;
        Loaded += (_, _) => { Refresh(); SetStatus(""); };
    }

    private void SetStatus(string text) => _status.Text = text;

    private void Refresh()
    {
        var keep = (_grid.SelectedItem as NoticeItem)?.Id;
        var items = _center.Items.Where(i => !_onlyUnread.IsChecked.GetValueOrDefault() || !i.Read).ToList();
        _grid.ItemsSource = items;
        if (keep is { } id) _grid.SelectedItem = items.FirstOrDefault(i => i.Id == id);
        if (_grid.SelectedItem is null) OnSelected();
        if (items.Count == 0) SetStatus(_center.Items.Count == 0 ? "Nenhum aviso ainda." : "Nenhum aviso não lido.");
    }

    private void Reselect(Guid id) => _grid.SelectedItem = (_grid.ItemsSource as IEnumerable<NoticeItem>)?.FirstOrDefault(i => i.Id == id);

    private void OnSelected()
    {
        var n = _grid.SelectedItem as NoticeItem;
        _detail.Text = n is null ? "" : n.Text;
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
