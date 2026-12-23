using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using MonitorSVN.Models;
using MonitorSVN.Services;

namespace MonitorSVN;

/// <summary>
/// Scripts a rodar: o usuario informa a pasta que tem uma subpasta por versao, marca quais versoes entram e a tela
/// varre os .sql (pasta SCRIPTS de cada uma), mostrando o que rodar e o que e duplicado (mesmo nome e tamanho).
/// Se um banco modelo (MySQL) for escolhido, confere os ADD COLUMN de cada script com a estrutura dele.
/// Exporta CSV e gera um .sql unico com o que falta rodar.
/// </summary>
public sealed class ScriptsWindow : Window
{
    private sealed class FolderItem
    {
        public string Name { get; init; } = "";
        public bool Checked { get; set; }
    }

    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly TextBox _root = new() { Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _sub = new() { Width = 120, Height = 32, VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "Subpasta de cada versão onde ficam os .sql. Vazio = a própria pasta da versão." };
    private readonly ListBox _folders = new() { Height = 132 };
    private const string NoCompare = "(não comparar com o banco)";
    private readonly TextBox _host = new() { Width = 170, Height = 32, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "IP ou nome do servidor MySQL." };
    private readonly TextBox _port = new() { Width = 70, Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _user = new() { Width = 130, Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly PasswordBox _pass = new() { Width = 150, Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ComboBox _db = new() { Width = 220, Height = 32, ToolTip = "Banco modelo da versão. O app só lê a estrutura (information_schema), nunca altera o banco." };
    private readonly Button _connect = new() { Content = "Conectar", Width = 100, Height = 32, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBox _detail = new() { IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 13 };
    private readonly Button _cfgToggle = new() { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Height = 30, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 0, 6) };
    private readonly TextBlock _cfgText = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private ScrollViewer _topScroll = new();
    private readonly DataGrid _grid = ResumoWindow.NewGrid(double.PositiveInfinity);
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button _scan = new() { Content = "Varrer", Width = 110, Height = 34, IsDefault = true };
    private readonly CheckBox _incUnverif = new() { Content = "Incluir no .sql os comandos que não dá para conferir", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0),
        ToolTip = "INSERT, UPDATE e outros comandos que não dá para conferir pela estrutura do banco. Vão numa seção própria, no fim do arquivo, para você revisar." };
    private readonly CheckBox _incSuggest = new() { Content = "Incluir sugestões para o que diverge (revise)", IsChecked = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0),
        ToolTip = "Gera, numa seção à parte, ALTER ... MODIFY/ADD e DROP + CREATE para o que existe diferente no banco. Mudar uma coluna que já existe pode perder dados: revise antes de rodar." };
    private readonly Button _markRun = new() { Content = "Marcar como rodados", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false,
        ToolTip = "Depois de rodar o .sql gerado, marque: nas próximas varreduras esses scripts saem da lista. É só um registro do app (nada é alterado no banco)." };
    private readonly Button _unmark = new() { Content = "Desmarcar selecionado", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false,
        ToolTip = "Tira a marca de \"já rodado\" do script selecionado." };
    private readonly ScriptsRunStore _runStore;
    private List<ScriptRow> _exported = new();
    private string _scanServer = "";
    private string? _scanDatabase;
    private readonly ComboBox _filter = new() { Width = 230, Height = 30, ToolTip = "Filtra a tabela e o CSV por situação. O .sql único não usa o filtro: sempre leva tudo que falta." };
    private readonly TextBox _find = new() { Width = 260, Height = 30, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Procura no nome do script (ex.: 2856), na versão e no resumo dos comandos." };
    private readonly TextBlock _shown = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly ProgressBar _progress = new() { Height = 6, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Button _cancel = new() { Content = "Cancelar", Width = 90, Height = 34, Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Button _csvCmd = new() { Content = "CSV por comando", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false,
        ToolTip = "Uma linha por comando, com o tipo que o script pede e o que o banco tem. Serve para investigar divergências em planilha." };
    private System.ComponentModel.ICollectionView? _view;
    private readonly Button _csv = new() { Content = "Exportar CSV", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
    private readonly Button _sql = new() { Content = "Gerar .sql único", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
    private List<ScriptRow> _rows = new();
    private CancellationTokenSource? _cts;

    public ScriptsWindow(Window owner, AppSettings settings, Action save, ScriptsRunStore runStore)
    {
        _runStore = runStore;
        _settings = settings;
        _save = save;
        Title = "Scripts a rodar";
        // nao passa da tela: em notebook de 768 px a janela antiga ficava cortada
        var work = SystemParameters.WorkArea;
        Width = Math.Min(1000, work.Width - 40);
        Height = Math.Min(900, work.Height - 40);
        MinWidth = Math.Min(820, Width);
        MinHeight = Math.Min(620, Height);
        // janela independente (sem Owner): a principal continua utilizavel; por isso aparece na barra de tarefas
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "SurfaceBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        ThemeManager.Attach(this);

        _root.Text = settings.ScriptsRoot;
        _sub.Text = settings.ScriptsSubfolder;
        _host.Text = settings.MySqlHost;
        _port.Text = settings.MySqlPort.ToString();
        _user.Text = settings.MySqlUser;
        _pass.Password = settings.MySqlPassword;
        _db.Items.Add(NoCompare);
        _db.SelectedIndex = 0;
        // o banco salvo ja vem escolhido: Varrer usa o servidor e a senha salvos; Conectar so serve para trocar de banco
        if (!string.IsNullOrWhiteSpace(settings.MySqlDatabase) && !string.IsNullOrWhiteSpace(settings.MySqlHost))
        {
            _db.Items.Add(settings.MySqlDatabase);
            _db.SelectedItem = settings.MySqlDatabase;
        }
        _connect.Click += async (_, _) => await ConnectAsync();

        var browse = new Button { Content = "Procurar…", Width = 100, Height = 32, Margin = new Thickness(8, 0, 0, 0) };
        browse.Click += (_, _) => Browse();
        var load = new Button { Content = "Listar pastas", Width = 110, Height = 32, Margin = new Thickness(8, 0, 0, 0) };
        load.Click += (_, _) => LoadFolders();

        var rootRow = new Grid();
        rootRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rootRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rootRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(browse, 1);
        Grid.SetColumn(load, 2);
        rootRow.Children.Add(_root);
        rootRow.Children.Add(browse);
        rootRow.Children.Add(load);

        _folders.ItemTemplate = FolderTemplate();
        _folders.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
        ScrollViewer.SetHorizontalScrollBarVisibility(_folders, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(_folders, ScrollBarVisibility.Auto);
        // no fim da lista a roda do mouse passa para a configuracao (o ScrollViewer de dentro engolia o gesto)
        _folders.PreviewMouseWheel += (_, e) =>
        {
            var inner = FindScrollViewer(_folders);
            if (inner is null) return;
            var atTop = e.Delta > 0 && inner.VerticalOffset <= 0;
            var atBottom = e.Delta < 0 && inner.VerticalOffset >= inner.ScrollableHeight;
            if (!atTop && !atBottom) return;
            e.Handled = true;
            _topScroll.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = _folders });
        };
        var all = new Button { Content = "Marcar todas", Height = 28, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 6, 8, 0) };
        var none = new Button { Content = "Desmarcar todas", Height = 28, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 6, 0, 0) };
        all.Click += (_, _) => SetAll(true);
        none.Click += (_, _) => SetAll(false);
        var marks = new StackPanel { Orientation = Orientation.Horizontal };
        marks.Children.Add(all);
        marks.Children.Add(none);
        var subLabel = new TextBlock { Text = "Subpasta dos scripts em cada versão", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 6, 8, 0) };
        subLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _sub.Margin = new Thickness(0, 6, 0, 0);
        marks.Children.Add(subLabel);
        marks.Children.Add(_sub);

        var statusStyle = new Style(typeof(TextBlock));
        statusStyle.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
        void Tint(string status, string brush)
        {
            var t = new DataTrigger { Binding = new System.Windows.Data.Binding(nameof(ScriptRow.Status)), Value = status };
            t.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension(brush)));
            statusStyle.Triggers.Add(t);
        }
        Tint("Rodar", "WarningBrush");
        Tint("Não verificável", "WarningBrush");
        Tint("Divergente", "DangerBrush");
        Tint("Tabela ausente", "DangerBrush");
        Tint("Já aplicado", "SuccessBrush");
        Tint("Já rodado", "SuccessBrush");
        Tint("Repetido", "TextMutedBrush");
        Tint("Duplicado", "TextMutedBrush");
        _grid.Columns.Add(new DataGridTextColumn { Header = "Situação", Binding = new System.Windows.Data.Binding(nameof(ScriptRow.Status)), Width = 130, ElementStyle = statusStyle });
        ResumoWindow.AddColumn(_grid, "Versão", nameof(ScriptRow.Version), 160);
        ResumoWindow.AddColumn(_grid, "Script", nameof(ScriptRow.Name), 170);
        ResumoWindow.AddColumn(_grid, "Tamanho", nameof(ScriptRow.SizeText), 80);
        _grid.Columns.Add(new DataGridTextColumn { Header = "Comandos", Binding = new System.Windows.Data.Binding(nameof(ScriptRow.Summary)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _grid.Columns[2].SortMemberPath = nameof(ScriptRow.Number);   // SCRIPT_99 antes de SCRIPT_100
        _grid.Columns[3].SortMemberPath = nameof(ScriptRow.Size);
        _grid.VerticalAlignment = VerticalAlignment.Stretch;
        _grid.SelectionChanged += (_, _) => { ShowDetail(); _unmark.IsEnabled = _grid.SelectedItem is ScriptRow { RunMark: not null }; };
        _detail.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        _detail.SetResourceReference(ForegroundProperty, "TextBrush");

        _scan.SetResourceReference(StyleProperty, "PrimaryButton");
        _scan.Click += async (_, _) => await ScanAsync();
        _csv.Click += (_, _) => ExportCsv();
        _csvCmd.Click += (_, _) => ExportCommandsCsv();
        _cancel.Click += (_, _) => _cts?.Cancel();
        _filter.SelectionChanged += (_, _) => ApplyFilter();
        _find.TextChanged += (_, _) => ApplyFilter();
        _markRun.Click += (_, _) => MarkRun();
        _unmark.Click += (_, _) => Unmark();
        _sql.Click += (_, _) => ExportSql();
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

        var close = new Button { Content = "Fechar", Width = 90, Height = 34, IsCancel = true };
        var options = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        options.Children.Add(_scan);
        options.Children.Add(_cancel);
        options.Children.Add(new Border { Width = 16 });
        options.Children.Add(_incUnverif);
        options.Children.Add(_incSuggest);
        var actions = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        actions.Children.Add(_csv);
        actions.Children.Add(_csvCmd);
        actions.Children.Add(_sql);
        actions.Children.Add(_markRun);
        actions.Children.Add(_unmark);
        actions.Children.Add(close);
        var buttons = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(options);
        buttons.Children.Add(actions);

        TextBlock Lbl(string t, double top = 0)
        {
            var l = new TextBlock { Text = t, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 4) };
            l.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            return l;
        }


        TextBlock Small(string t, Thickness m)
        {
            var l = new TextBlock { Text = t, VerticalAlignment = VerticalAlignment.Center, Margin = m };
            l.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            return l;
        }
        var dbRow = new StackPanel { Orientation = Orientation.Horizontal };
        dbRow.Children.Add(_host);
        dbRow.Children.Add(Small("porta", new Thickness(10, 0, 4, 0)));
        dbRow.Children.Add(_port);
        dbRow.Children.Add(Small("usuário", new Thickness(10, 0, 4, 0)));
        dbRow.Children.Add(_user);
        dbRow.Children.Add(Small("senha", new Thickness(10, 0, 4, 0)));
        dbRow.Children.Add(_pass);
        dbRow.Children.Add(_connect);
        var dbPick = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        dbPick.Children.Add(Small("banco modelo", new Thickness(0, 0, 8, 0)));
        dbPick.Children.Add(_db);

        var top = new StackPanel();
        top.Children.Add(Lbl("Pasta das versões (cada subpasta é uma versão)"));
        top.Children.Add(rootRow);
        top.Children.Add(Lbl("Versões a varrer", 10));
        top.Children.Add(_folders);
        top.Children.Add(marks);
        top.Children.Add(Lbl("Servidor MySQL (opcional: compara os ADD de coluna com o banco modelo)", 10));
        top.Children.Add(dbRow);
        top.Children.Add(dbPick);

        var root = new Grid { Margin = new Thickness(20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                          // 0 configuracao
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                          // 1 filtro
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 150 });   // 2 tabela
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                          // 3 divisor
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 180 });   // 4 detalhe (metade da area: o resultado de cada comando precisa de espaco)
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                          // 5 progresso e status
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                          // 6 botoes

        // a configuracao rola quando a janela e baixa e recolhe depois da varredura, para a tabela ficar com o espaco
        _topScroll = new ScrollViewer { Content = top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };
        SizeChanged += (_, _) => _topScroll.MaxHeight = Math.Max(170, ActualHeight * 0.65);
        _cfgToggle.Content = _cfgText;
        _cfgToggle.Click += (_, _) => SetConfigVisible(_topScroll.Visibility != Visibility.Visible);
        var config = new StackPanel();
        config.Children.Add(_cfgToggle);
        config.Children.Add(_topScroll);

        var filterBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        var showLbl = new TextBlock { Text = "Mostrar", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        var findLbl = new TextBlock { Text = "Buscar", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 6, 0) };
        showLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        findLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _shown.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        filterBar.Children.Add(showLbl);
        filterBar.Children.Add(_filter);
        filterBar.Children.Add(findLbl);
        filterBar.Children.Add(_find);
        filterBar.Children.Add(_shown);

        var splitter = new GridSplitter
        {
            Height = 6, Margin = new Thickness(0, 6, 0, 6), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext, ResizeDirection = GridResizeDirection.Rows, Cursor = Cursors.SizeNS,
            ToolTip = "Arraste para dar mais espaço à tabela ou aos detalhes"
        };
        splitter.SetResourceReference(BackgroundProperty, "BorderBrush");

        var statusPanel = new StackPanel();
        statusPanel.Children.Add(_progress);
        statusPanel.Children.Add(_status);

        Grid.SetRow(config, 0);
        Grid.SetRow(filterBar, 1);
        Grid.SetRow(_grid, 2);
        _grid.Margin = new Thickness(0);
        Grid.SetRow(splitter, 3);
        Grid.SetRow(_detail, 4);
        Grid.SetRow(statusPanel, 5);
        Grid.SetRow(buttons, 6);
        root.Children.Add(config);
        root.Children.Add(filterBar);
        root.Children.Add(_grid);
        root.Children.Add(splitter);
        root.Children.Add(_detail);
        root.Children.Add(statusPanel);
        root.Children.Add(buttons);
        Content = root;

        SetConfigVisible(true);
        Loaded += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_root.Text)) LoadFolders();
            SetStatus(SelectedDatabase is { } saved
                ? $"Banco modelo: {saved} (salvo). Marque as versões e clique em Varrer; use Conectar só para trocar de banco."
                : "Informe a pasta das versões, marque as que entram e clique em Varrer.");
        };
        Closed += (_, _) => { _cts?.Cancel(); Persist(); };
    }

    private static DataTemplate FolderTemplate()
    {
        var factory = new FrameworkElementFactory(typeof(CheckBox));
        factory.SetBinding(ContentControl.ContentProperty, new System.Windows.Data.Binding(nameof(FolderItem.Name)));
        factory.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
            new System.Windows.Data.Binding(nameof(FolderItem.Checked)) { Mode = System.Windows.Data.BindingMode.TwoWay });
        factory.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 2, 2, 2));
        factory.SetValue(FrameworkElement.WidthProperty, 250.0);
        factory.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding(nameof(FolderItem.Name)));
        return new DataTemplate { VisualTree = factory };
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            if (FindScrollViewer(child) is { } found) return found;
        }
        return null;
    }

    private void SetStatus(string text) => _status.Text = text;

    /// <summary>Mostra ou recolhe a configuracao; recolhida, o botao resume pasta, versoes marcadas e banco.</summary>
    private void SetConfigVisible(bool visible)
    {
        _topScroll.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible) { _cfgText.Text = "▾ Configuração (recolher)"; return; }
        var root = string.IsNullOrWhiteSpace(_root.Text) ? "sem pasta" : _root.Text.Trim();
        var db = SelectedDatabase is { } d ? "banco " + d : "sem comparar com o banco";
        _cfgText.Text = $"▸ Configuração (clique para abrir): {root} · {Items.Count(i => i.Checked)} versão(ões) · {db}";
    }

    private string? SelectedDatabase => _db.SelectedItem is string d && d != NoCompare ? d : null;

    private int PortValue => int.TryParse(_port.Text, out var p) && p is > 0 and < 65536 ? p : 3306;

    private async Task ConnectAsync()
    {
        if (string.IsNullOrWhiteSpace(_host.Text)) { SetStatus("Informe o servidor (IP) do MySQL."); return; }
        _connect.IsEnabled = false;
        SetStatus("Conectando ao MySQL…");
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var dbs = await MySqlSchema.ListDatabasesAsync(_host.Text, PortValue, _user.Text, _pass.Password, cts.Token);
            var keep = SelectedDatabase ?? _settings.MySqlDatabase;
            _db.Items.Clear();
            _db.Items.Add(NoCompare);
            foreach (var d in dbs) _db.Items.Add(d);
            _db.SelectedItem = dbs.Contains(keep, StringComparer.OrdinalIgnoreCase) ? dbs.First(d => string.Equals(d, keep, StringComparison.OrdinalIgnoreCase)) : NoCompare;
            SetStatus($"Conectado. {dbs.Count} banco(s): escolha o banco modelo da versão e clique em Varrer.");
        }
        catch (Exception ex)
        {
            AppLog.Warn("Conexão com o MySQL falhou.", ex);
            SetStatus("Não foi possível conectar ao MySQL: " + ex.Message);
        }
        finally
        {
            Mouse.OverrideCursor = null;
            _connect.IsEnabled = true;
        }
    }

    private void ShowDetail()
    {
        _detail.Text = _grid.SelectedItem is ScriptRow { Check: { } check } ? ScriptChecker.Describe(check)
            : _grid.SelectedItem is ScriptRow { Duplicate: true } ? "Duplicado: já aparece antes, com o mesmo nome e tamanho."
            : "";
    }

    private IEnumerable<FolderItem> Items => _folders.Items.OfType<FolderItem>();

    private void SetAll(bool value)
    {
        foreach (var i in Items) i.Checked = value;
        _folders.Items.Refresh();
    }

    private void Browse()
    {
        var dlg = new OpenFolderDialog { Title = "Pasta que tem uma subpasta por versão" };
        if (Directory.Exists(_root.Text)) dlg.InitialDirectory = _root.Text;
        if (dlg.ShowDialog(this) != true) return;
        _root.Text = dlg.FolderName;
        LoadFolders();
    }

    private void LoadFolders()
    {
        var path = _root.Text.Trim();
        _folders.Items.Clear();
        if (!Directory.Exists(path))
        {
            SetStatus("A pasta não existe ou não está acessível: " + path);
            return;
        }
        var saved = new HashSet<string>(_settings.ScriptsFolders, StringComparer.OrdinalIgnoreCase);
        var same = string.Equals(path, _settings.ScriptsRoot, StringComparison.OrdinalIgnoreCase);
        foreach (var name in ScriptScanner.ListFolders(path))
            _folders.Items.Add(new FolderItem { Name = name, Checked = same && saved.Contains(name) });
        SetStatus(_folders.Items.Count == 0 ? "Não há subpastas nessa pasta." : $"{_folders.Items.Count} pasta(s). Marque as versões e clique em Varrer.");
    }

    private void Persist()
    {
        _settings.ScriptsRoot = _root.Text.Trim();
        _settings.ScriptsSubfolder = _sub.Text.Trim();
        _settings.MySqlHost = _host.Text.Trim();
        _settings.MySqlPort = int.TryParse(_port.Text, out var port) && port is > 0 and < 65536 ? port : 3306;
        _settings.MySqlUser = _user.Text.Trim();
        _settings.MySqlPassword = _pass.Password;
        _settings.MySqlDatabase = SelectedDatabase ?? "";
        if (_folders.Items.Count > 0)
            _settings.ScriptsFolders = Items.Where(i => i.Checked).Select(i => i.Name).ToList();
        _save();
    }

    private async Task ScanAsync()
    {
        var chosen = Items.Where(i => i.Checked).Select(i => i.Name).ToList();
        if (chosen.Count == 0) { SetStatus("Marque ao menos uma versão."); return; }
        if (SelectedDatabase is not null && string.IsNullOrWhiteSpace(_host.Text)) { SetStatus("Informe o servidor (IP) do MySQL, ou escolha \"(não comparar com o banco)\"."); return; }
        Persist();
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var root = _root.Text.Trim();
        var sub = _sub.Text.Trim();
        var database = SelectedDatabase;
        var host = _host.Text;
        var port = PortValue;
        var user = _user.Text;
        var pass = _pass.Password;
        _scanDatabase = database;
        _scanServer = $"{host.Trim()}:{port}";
        _exported = new();
        _markRun.IsEnabled = false;

        _scan.IsEnabled = false;
        _cancel.Visibility = Visibility.Visible;
        _csv.IsEnabled = _csvCmd.IsEnabled = _sql.IsEnabled = false;
        _grid.ItemsSource = null;
        _view = null;
        _progress.Visibility = Visibility.Visible;
        _progress.IsIndeterminate = true;
        SetStatus("Listando os scripts das pastas…");
        Mouse.OverrideCursor = Cursors.AppStarting;
        try
        {
            var problems = new List<string>();
            _rows = await Task.Run(() => ScriptScanner.Scan(root, chosen, sub, problems, ct), ct);
            if (database is not null)
            {
                SetStatus($"Lendo a estrutura do banco {database}…");
                var schema = await MySqlSchema.LoadAsync(host, port, user, pass, database, ct);
                var rows = _rows;
                var total = rows.Count(r => !r.Duplicate);
                _progress.IsIndeterminate = false;
                _progress.Maximum = Math.Max(1, total);
                _progress.Value = 0;
                IProgress<int> progress = new Progress<int>(n =>
                {
                    _progress.Value = n;
                    SetStatus($"Conferindo os scripts com o banco: {n:N0} de {total:N0}…");
                });
                var done = 0;
                // vários scripts ao mesmo tempo: a leitura pela rede é o que demora, e o schema só é lido
                await Task.Run(() =>
                {
                    Parallel.ForEach(rows.Where(r => !r.Duplicate), new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, r =>
                    {
                        try { r.Check = ScriptChecker.Check(r.ReadText(), schema); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { lock (problems) problems.Add($"{r.Name}: {ex.Message}"); }
                        var n = Interlocked.Increment(ref done);
                        if (n % 25 == 0 || n == total) progress.Report(n);
                    });
                    ct.ThrowIfCancellationRequested();
                    _runStore.Apply(_scanServer, database, rows);
                    ScriptChecker.MarkRepeated(rows);
                }, ct);
            }
            _grid.ItemsSource = _rows;
            _view = System.Windows.Data.CollectionViewSource.GetDefaultView(_rows);
            _view.Filter = Matches;
            BuildFilter(keep: false);
            var toRun = _rows.Count(r => r.NeedsRun());
            var text = Summary(database, chosen.Count);
            if (problems.Count > 0) text += Environment.NewLine + string.Join(" | ", problems);
            SetStatus(text);
            _csv.IsEnabled = _rows.Count > 0;
            _csvCmd.IsEnabled = database is not null && _rows.Count > 0;
            _sql.IsEnabled = toRun > 0 || _rows.Any(r => r.HasSuggestions);
            _detail.Text = "";
            SetConfigVisible(false);
            AppLog.Info($"Scripts a rodar: {_rows.Count} em {chosen.Count} versão(ões), {toRun} a rodar, {problems.Count} problema(s).");
        }
        catch (OperationCanceledException)
        {
            _rows = new();
            _grid.ItemsSource = null;
            SetStatus("Varredura cancelada.");
        }
        catch (Exception ex) when (database is not null && ex is not IOException)
        {
            AppLog.Warn("Comparação com o banco falhou.", ex);
            SetStatus("Não foi possível ler o banco " + database + ": " + ex.Message);
        }
        finally
        {
            Mouse.OverrideCursor = null;
            _progress.Visibility = Visibility.Collapsed;
            _cancel.Visibility = Visibility.Collapsed;
            _scan.IsEnabled = true;
        }
    }

    // itens do combo sao texto puro (o tema do combo mostrava o objeto inteiro quando o item era um record); a situacao de cada posicao fica aqui
    private List<string?> _filterKeys = new() { null };

    private string? SelectedStatus => _filter.SelectedIndex >= 0 && _filter.SelectedIndex < _filterKeys.Count ? _filterKeys[_filter.SelectedIndex] : null;

    private static readonly string[] StatusOrder = { "Rodar", "Tabela ausente", "Divergente", "Não verificável", "Já aplicado", "Repetido", "Já rodado", "Duplicado", "Vazio" };

    /// <summary>Monta o filtro por situação, com a contagem de cada uma; com <paramref name="keep"/> mantém a situação escolhida.</summary>
    private void BuildFilter(bool keep)
    {
        var current = keep ? SelectedStatus : null;
        var keys = new List<string?> { null };
        var items = new List<string> { $"Todos ({_rows.Count:N0})" };
        foreach (var st in StatusOrder)
        {
            var n = _rows.Count(r => r.Status == st);
            if (n > 0) { keys.Add(st); items.Add($"{st} ({n:N0})"); }
        }
        _filterKeys = keys;
        _filter.ItemsSource = items;
        var at = keys.IndexOf(current);
        _filter.SelectedIndex = at >= 0 ? at : 0;
        if (!keep) _find.Clear();
        ApplyFilter();
    }

    private bool Matches(object o)
    {
        if (o is not ScriptRow r) return false;
        if (SelectedStatus is { } st && r.Status != st) return false;
        var q = _find.Text.Trim();
        return q.Length == 0
               || r.Name.Contains(q, StringComparison.OrdinalIgnoreCase)
               || r.Version.Contains(q, StringComparison.OrdinalIgnoreCase)
               || r.Summary.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void ApplyFilter()
    {
        if (_view is null) return;
        _view.Refresh();
        _shown.Text = $"mostrando {_view.Cast<object>().Count():N0} de {_rows.Count:N0}";
    }

    /// <summary>O que a tabela mostra agora (filtro e ordem da tela): vale para os CSV. O .sql unico nao usa o filtro.</summary>
    private List<ScriptRow> Visible() => _view is null ? _rows : _view.Cast<ScriptRow>().ToList();

    private string Summary(string? database, int versions)
    {
        int N(string st) => _rows.Count(r => r.Status == st);
        if (database is null)
            return $"{_rows.Count:N0} script(s) em {versions} versão(ões): {_rows.Count(r => r.NeedsRun()):N0} a rodar, {N("Duplicado"):N0} duplicado(s) (mesmo nome e tamanho). Sem comparar com o banco.";
        var parts = new List<string>
        {
            $"{N("Rodar"):N0} com comando(s) que falta(m)",
            $"{N("Não verificável"):N0} só com comandos não verificáveis",
            $"{N("Já aplicado"):N0} já aplicado(s)",
            $"{N("Divergente"):N0} divergente(s)"
        };
        if (N("Tabela ausente") > 0) parts.Insert(1, $"{N("Tabela ausente"):N0} só com comandos em tabela que não existe no banco");
        if (N("Repetido") > 0) parts.Add($"{N("Repetido"):N0} repetido(s) em outro script");
        if (N("Já rodado") > 0) parts.Add($"{N("Já rodado"):N0} já rodado(s) (marcados)");
        if (N("Duplicado") > 0) parts.Add($"{N("Duplicado"):N0} duplicado(s)");
        return $"{_rows.Count:N0} script(s) em {versions} versão(ões), comparados com o banco {database}: " + string.Join(", ", parts) + ".";
    }

    private void MarkRun()
    {
        if (_scanDatabase is null || _exported.Count == 0) return;
        var ask = MessageBox.Show(this,
            $"Marcar {_exported.Count} script(s) como já rodados no banco {_scanDatabase}?{Environment.NewLine}{Environment.NewLine}" +
            "Eles saem das próximas varreduras desse banco. É só um registro neste computador: nada é executado nem alterado no banco.",
            "Marcar como rodados", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (ask != MessageBoxResult.Yes) return;
        try
        {
            _runStore.Mark(_scanServer, _scanDatabase, _exported, DateTime.Now);
            _runStore.Apply(_scanServer, _scanDatabase, _rows);
            ScriptChecker.MarkRepeated(_rows);
            _grid.Items.Refresh();
            BuildFilter(keep: true);
            SetStatus($"{_exported.Count} script(s) marcado(s) como rodados no banco {_scanDatabase}.");
            AppLog.Info($"Scripts marcados como rodados em {_scanServer}/{_scanDatabase}: {_exported.Count}.");
            _exported = new();
            _markRun.IsEnabled = false;
            _sql.IsEnabled = _rows.Any(r => r.NeedsRun() || r.HasSuggestions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus("Não foi possível gravar o registro: " + ex.Message);
        }
    }

    private void Unmark()
    {
        if (_grid.SelectedItem is not ScriptRow { RunMark: not null } row || _scanDatabase is null) return;
        try
        {
            _runStore.Unmark(_scanServer, _scanDatabase, row);
            row.RunMark = null;
            ScriptChecker.MarkRepeated(_rows);
            _grid.Items.Refresh();
            BuildFilter(keep: true);
            _unmark.IsEnabled = false;
            _sql.IsEnabled = _rows.Any(r => r.NeedsRun() || r.HasSuggestions);
            SetStatus($"{row.Name}: marca de rodado removida.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus("Não foi possível gravar o registro: " + ex.Message);
        }
    }

    private void ExportCsv()
    {
        var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "scripts_a_rodar.csv" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var visible = Visible();
            File.WriteAllText(dlg.FileName, ScriptScanner.ToCsv(visible), new System.Text.UTF8Encoding(true));
            SetStatus($"CSV gravado em {dlg.FileName} ({visible.Count:N0} linha(s), as que estão na tabela).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus("Não foi possível gravar o CSV: " + ex.Message); }
    }

    private void ExportCommandsCsv()
    {
        if (_scanDatabase is null) { SetStatus("O CSV por comando precisa de um banco escolhido (a comparação gera os tipos)."); return; }
        var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "scripts_por_comando.csv" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var visible = Visible();
            File.WriteAllText(dlg.FileName, ScriptScanner.ToCommandsCsv(visible), new System.Text.UTF8Encoding(true));
            SetStatus($"CSV por comando gravado em {dlg.FileName} (scripts que estão na tabela: {visible.Count:N0}).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus("Não foi possível gravar o CSV: " + ex.Message); }
    }

    private void ExportSql()
    {
        var problems = new List<string>();
        var include = _incUnverif.IsChecked == true;
        var suggest = _incSuggest.IsChecked == true;
        byte[] data;
        try { data = ScriptScanner.Combine(_rows, problems, include, _scanDatabase, suggest); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus("Não foi possível ler os scripts: " + ex.Message); return; }
        if (data.Length == 0)
        {
            SetStatus("Nada a gravar: nenhum script falta rodar" + (suggest ? "." : " (e as sugestões estão desmarcadas)."));
            return;
        }
        var dlg = new SaveFileDialog { Filter = "Script SQL (*.sql)|*.sql", FileName = "scripts_a_rodar.sql" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllBytes(dlg.FileName, data);
            _exported = _rows.Where(r => r.NeedsRun(include)).ToList();
            _markRun.IsEnabled = _scanDatabase is not null && _exported.Count > 0;
            var text = $"Gravado em {dlg.FileName} ({_exported.Count} script(s) a rodar" +
                       (suggest ? $", {_rows.Count(r => r.HasSuggestions)} com sugestões" : "") + ").";
            if (problems.Count > 0) text += Environment.NewLine + "Não leu: " + string.Join(" | ", problems);
            SetStatus(text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus("Não foi possível gravar o .sql: " + ex.Message); }
    }
}
