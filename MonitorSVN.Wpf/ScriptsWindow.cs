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
    private const string AutoDb = "(automático)";

    private sealed class FolderItem
    {
        public string Name { get; init; } = "";
        public bool Checked { get; set; }
        /// <summary>Banco escolhido para esta versao; vazio = automatico (sugerido pelo nome ou o banco padrao).</summary>
        public string Database { get; set; } = "";
        public string DatabaseChoice
        {
            get => Database.Length == 0 ? AutoDb : Database;
            set => Database = value is null || value == AutoDb ? "" : value;
        }
    }

    private readonly System.Collections.ObjectModel.ObservableCollection<string> _dbChoices = new() { AutoDb };
    private readonly CheckBox _suggest = new() { Content = "Sugerir o banco pelo nome da versão", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0),
        ToolTip = "48.2.30.72 → BANCO_AUTCOM_379_48_02_30_72 (o 379 vem do nome da pasta das versões). Usa o banco sugerido se ele existir no servidor; senão, o banco padrão. A escolha manual de cada versão vale sempre." };
    private readonly CheckBox _strict = new() { Content = "Comparar também NULL e DEFAULT", IsChecked = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0),
        ToolTip = "Coluna que existe com o tipo certo, mas com NULL/NOT NULL ou DEFAULT diferente do script, passa a divergir. Gera mais divergências: ligue para uma conferência mais rigorosa." };
    private readonly CheckBox _checkData = new() { Content = "Conferir INSERT/UPDATE/DELETE com SELECT", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0),
        ToolTip = "Consulta os dados do banco (só SELECT, em sessão somente leitura) para saber se um INSERT, UPDATE ou DELETE simples já foi aplicado. INSERT pela chave primária; UPDATE e DELETE contando as linhas que ainda não estão no estado pedido. O que não dá para entender com segurança continua não verificável. Deixa a varredura mais lenta." };
    private readonly CheckBox _dangerOnly = new() { Content = "Só com comandos destrutivos", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0),
        ToolTip = "Mostra só os scripts que ainda têm DROP TABLE/COLUMN, DELETE, TRUNCATE ou UPDATE sem WHERE para rodar." };
    private readonly ComboBox _divFilter = new() { Width = 250, Height = 30, Margin = new Thickness(8, 0, 0, 0), ToolTip = "Filtra os scripts que têm divergência de um tipo (tipo, tamanho, sinal, NULL/DEFAULT, chave...)." };
    private List<string?> _divKeys = new() { null };
    private List<MissingTable> _absent = new();
    private List<TableCreate> _creates = new();
    private List<string> _scanDatabases = new();
    private readonly Button _open = new() { Content = "Abrir script", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false,
        ToolTip = "Abre o script selecionado no programa padrão (também com duplo clique na linha)." };
    private readonly Button _copy = new() { Content = "Copiar comandos", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false,
        ToolTip = "Copia para a área de transferência só os comandos que faltam do script selecionado, para colar direto no Workbench." };
    private readonly Button _absentBtn = new() { Content = "Tabelas ausentes", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false,
        ToolTip = "Lista as tabelas que não existem no banco e que comandos pendentes usam, e qual script as cria." };

    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly TextBox _root = new() { Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _sub = new() { Width = 120, Height = 32, VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "Subpasta de cada versão onde ficam os .sql. Vazio = a própria pasta da versão." };
    private readonly ListBox _folders = new() { Height = 190 };
    private const string NoCompare = "(não comparar com o banco)";
    private readonly TextBox _host = new() { Width = 170, Height = 32, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "IP ou nome do servidor MySQL." };
    private readonly TextBox _port = new() { Width = 70, Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _user = new() { Width = 130, Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly PasswordBox _pass = new() { Width = 150, Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ComboBox _db = new() { Width = 220, Height = 32, ToolTip = "Banco padrão: usado nas versões sem banco próprio e sem sugestão. O app só lê a estrutura (information_schema), nunca altera o banco." };
    private readonly Button _connect = new() { Content = "Conectar", Width = 100, Height = 32, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBox _detail = new() { IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 13,
        // o tema de TextBox fixa Height 32 e conteudo centralizado: aqui o campo ocupa a area toda, com a barra de rolagem na altura toda
        Height = double.NaN, VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch, Padding = new Thickness(8, 6, 8, 6) };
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
        _suggest.IsChecked = settings.ScriptsSuggestDatabase;
        _strict.IsChecked = settings.ScriptsCompareNullDefault;
        _checkData.IsChecked = settings.ScriptsCheckData;
        AddDbChoices(settings.ScriptsDatabases.Values.Append(settings.MySqlDatabase));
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
        _grid.SelectionChanged += (_, _) => { ShowDetail(); UpdateRowButtons(); };
        _grid.MouseDoubleClick += (_, e) =>
        {
            var d = e.OriginalSource as DependencyObject;
            while (d is not null && d is not DataGridRow)
                d = d is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            if (d is not null) OpenScript();
        };
        _open.Click += (_, _) => OpenScript();
        _copy.Click += (_, _) => CopyCommands();
        _absentBtn.Click += (_, _) => ShowAbsent();
        _divFilter.SelectionChanged += (_, _) => ApplyFilter();
        _dangerOnly.Click += (_, _) => ApplyFilter();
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
        options.Children.Add(_strict);
        options.Children.Add(_checkData);
        var actions = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        actions.Children.Add(_open);
        actions.Children.Add(_copy);
        actions.Children.Add(_absentBtn);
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
        dbPick.Children.Add(Small("banco padrão", new Thickness(0, 0, 8, 0)));
        dbPick.Children.Add(_db);
        dbPick.Children.Add(_suggest);

        var top = new StackPanel();
        top.Children.Add(Lbl("Pasta das versões (cada subpasta é uma versão)"));
        top.Children.Add(rootRow);
        top.Children.Add(Lbl("Versões a varrer (o combo de cada uma escolhe o banco dela; automático = sugerido pelo nome ou o banco padrão)", 10));
        top.Children.Add(_folders);
        top.Children.Add(marks);
        top.Children.Add(Lbl("Servidor MySQL (opcional: compara os ADD de coluna com o banco modelo)", 10));
        top.Children.Add(dbRow);
        top.Children.Add(dbPick);

        var root = new Grid { Margin = new Thickness(20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                          // 0 configuracao
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                          // 1 filtro
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 110 });   // 2 tabela
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                          // 3 divisor
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 130 });   // 4 detalhe (metade da area: o resultado de cada comando precisa de espaco)
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                          // 5 progresso e status
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                          // 6 botoes

        // a configuracao rola quando a janela e baixa e recolhe depois da varredura, para a tabela ficar com o espaco
        _topScroll = new ScrollViewer { Content = top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };
        // reserva o espaco fixo (filtro, divisor, status, botoes) + minimos da tabela e do detalhe; o resto e da configuracao
        SizeChanged += (_, _) => _topScroll.MaxHeight = Math.Max(120, ActualHeight - 40 - 36 - 400);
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
        filterBar.Children.Add(_divFilter);
        filterBar.Children.Add(_dangerOnly);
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

    private DataTemplate FolderTemplate()
    {
        var check = new FrameworkElementFactory(typeof(CheckBox));
        check.SetBinding(ContentControl.ContentProperty, new System.Windows.Data.Binding(nameof(FolderItem.Name)));
        check.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
            new System.Windows.Data.Binding(nameof(FolderItem.Checked)) { Mode = System.Windows.Data.BindingMode.TwoWay });
        check.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding(nameof(FolderItem.Name)));
        var combo = new FrameworkElementFactory(typeof(ComboBox));
        combo.SetValue(ItemsControl.ItemsSourceProperty, _dbChoices);
        combo.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedItemProperty,
            new System.Windows.Data.Binding(nameof(FolderItem.DatabaseChoice)) { Mode = System.Windows.Data.BindingMode.TwoWay });
        combo.SetValue(FrameworkElement.HeightProperty, 24.0);
        combo.SetValue(Control.FontSizeProperty, 11.0);
        combo.SetValue(FrameworkElement.MarginProperty, new Thickness(20, 2, 0, 0));
        combo.SetValue(FrameworkElement.ToolTipProperty, "Banco desta versão. Automático = sugerido pelo nome da versão (se existir) ou o banco padrão.");
        var stack = new FrameworkElementFactory(typeof(StackPanel));
        stack.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 2, 2, 4));
        stack.SetValue(FrameworkElement.WidthProperty, 250.0);
        stack.AppendChild(check);
        stack.AppendChild(combo);
        return new DataTemplate { VisualTree = stack };
    }

    private void AddDbChoices(IEnumerable<string> names)
    {
        foreach (var n in names)
            if (!string.IsNullOrWhiteSpace(n) && !_dbChoices.Contains(n, StringComparer.OrdinalIgnoreCase)) _dbChoices.Add(n);
    }

    private void UpdateRowButtons()
    {
        var row = _grid.SelectedItem as ScriptRow;
        _unmark.IsEnabled = row is { RunMark: not null };
        _open.IsEnabled = row is not null;
        _copy.IsEnabled = row is not null && row.NeedsRun(_incUnverif.IsChecked == true);
    }

    private void OpenScript()
    {
        if (_grid.SelectedItem is not ScriptRow row) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(row.Path) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            SetStatus($"Não foi possível abrir {row.Name}: {ex.Message}");
        }
    }

    private void CopyCommands()
    {
        if (_grid.SelectedItem is not ScriptRow row) return;
        var include = _incUnverif.IsChecked == true;
        try
        {
            string text;
            if (row.Check is null) text = row.ReadText();
            else
            {
                var bytes = ScriptScanner.Combine(new[] { row }, new List<string>(), include, null, false);
                text = row.TextEncoding.GetString(bytes);
            }
            if (string.IsNullOrWhiteSpace(text)) { SetStatus($"{row.Name}: nada a copiar (nenhum comando falta)."); return; }
            Clipboard.SetText(text);
            SetStatus($"{row.Name}: comandos copiados para a área de transferência ({row.Check?.Commands.Count(c => c.PendingMissing || (include && c.PendingUnverifiable)) ?? 0} comando(s)).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
        {
            SetStatus("Não foi possível copiar: " + ex.Message);
        }
    }

    private void ShowAbsent()
    {
        _grid.SelectedItem = null;
        _detail.Text = ScriptChecker.DescribeMissingTables(_absent);
        if (_absent.Count > 0) ShowCreates();
    }

    /// <summary>Alerta com o CREATE TABLE (achado em qualquer versao) de cada tabela que falta no banco.</summary>
    private void ShowCreates()
    {
        var text = ScriptScanner.DescribeCreates(_absent, _creates);
        var win = new Window
        {
            Title = "Tabelas ausentes: CREATE TABLE encontrados", Owner = this, Width = 900, Height = 640,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, FontFamily = FontFamily, FontSize = 13
        };
        win.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        win.SetResourceReference(ForegroundProperty, "TextBrush");
        ThemeManager.Attach(win);
        var box = new TextBox
        {
            Text = text, IsReadOnly = true, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 13,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Height = double.NaN, VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 12)
        };
        var copy = new Button { Content = "Copiar tudo", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0) };
        var save = new Button { Content = "Salvar .sql", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0) };
        var close = new Button { Content = "Fechar", Width = 90, Height = 34, IsCancel = true };
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(text); copy.Content = "Copiado"; }
            catch (System.Runtime.InteropServices.ExternalException) { copy.Content = "Não copiou"; }
        };
        save.Click += (_, _) =>
        {
            var dlg = new SaveFileDialog { Filter = "Script SQL (*.sql)|*.sql", FileName = "tabelas_ausentes.sql" };
            if (dlg.ShowDialog(win) != true) return;
            try { File.WriteAllText(dlg.FileName, text, new System.Text.UTF8Encoding(false)); save.Content = "Salvo"; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { save.Content = "Não salvou: " + ex.Message; }
        };
        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        bar.Children.Add(copy); bar.Children.Add(save); bar.Children.Add(close);
        var grid = new Grid { Margin = new Thickness(16) };
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(bar, 1);
        grid.Children.Add(box); grid.Children.Add(bar);
        win.Content = grid;
        win.Show();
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
            AddDbChoices(dbs);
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
            _folders.Items.Add(new FolderItem
            {
                Name = name,
                Checked = same && saved.Contains(name),
                Database = same && _settings.ScriptsDatabases.TryGetValue(name, out var chosenDb) ? chosenDb : ""
            });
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
        _settings.ScriptsSuggestDatabase = _suggest.IsChecked == true;
        _settings.ScriptsCompareNullDefault = _strict.IsChecked == true;
        _settings.ScriptsCheckData = _checkData.IsChecked == true;
        if (_folders.Items.Count > 0)
        {
            _settings.ScriptsFolders = Items.Where(i => i.Checked).Select(i => i.Name).ToList();
            _settings.ScriptsDatabases = Items.Where(i => i.Database.Length > 0).ToDictionary(i => i.Name, i => i.Database);
        }
        _save();
    }

    private async Task ScanAsync()
    {
        var chosen = Items.Where(i => i.Checked).Select(i => i.Name).ToList();
        if (chosen.Count == 0) { SetStatus("Marque ao menos uma versão."); return; }
        var explicitDb = Items.Where(i => i.Checked && i.Database.Length > 0).ToDictionary(i => i.Name, i => i.Database, StringComparer.OrdinalIgnoreCase);
        var database = SelectedDatabase;
        var wantsCompare = database is not null || explicitDb.Count > 0;
        if (wantsCompare && string.IsNullOrWhiteSpace(_host.Text)) { SetStatus("Informe o servidor (IP) do MySQL, ou escolha \"(não comparar com o banco)\" e deixe as versões no automático."); return; }
        Persist();
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var root = _root.Text.Trim();
        var sub = _sub.Text.Trim();
        var host = _host.Text;
        var port = PortValue;
        var user = _user.Text;
        var pass = _pass.Password;
        var suggest = _suggest.IsChecked == true;
        var strict = _strict.IsChecked == true;
        var checkData = _checkData.IsChecked == true;
        _scanDatabases = new();
        _scanServer = $"{host.Trim()}:{port}";
        _exported = new();
        _markRun.IsEnabled = false;
        _absent = new();
        _absentBtn.IsEnabled = false;

        _scan.IsEnabled = false;
        _cancel.Visibility = Visibility.Visible;
        _csv.IsEnabled = _csvCmd.IsEnabled = _sql.IsEnabled = false;
        _grid.ItemsSource = null;
        _view = null;
        _progress.Visibility = Visibility.Visible;
        _progress.IsIndeterminate = true;
        SetStatus("Listando os scripts das pastas…");
        Mouse.OverrideCursor = Cursors.AppStarting;
        string? reading = null;
        try
        {
            var problems = new List<string>();
            _rows = await Task.Run(() => ScriptScanner.Scan(root, chosen, sub, problems, ct), ct);
            var dbNames = new List<string>();
            if (wantsCompare)
            {
                var available = new List<string>();
                if (suggest)
                {
                    SetStatus("Consultando os bancos do servidor…");
                    available = await MySqlSchema.ListDatabasesAsync(host, port, user, pass, ct);
                    AddDbChoices(available);
                }
                string? DbFor(string version) =>
                    explicitDb.TryGetValue(version, out var e) ? e
                    : suggest && ScriptScanner.SuggestDatabase(root, version, available) is { } s ? s
                    : database;
                foreach (var r in _rows) r.Database = DbFor(r.Version);
                var groups = _rows.Where(r => !r.Duplicate && r.Database is not null)
                    .GroupBy(r => r.Database!, StringComparer.OrdinalIgnoreCase).Select(g => (Db: g.Key, Items: g.ToList())).ToList();
                dbNames = groups.Select(g => g.Db).ToList();
                var total = groups.Sum(g => g.Items.Count);
                _progress.Maximum = Math.Max(1, total);
                _progress.Value = 0;
                var done = 0;
                foreach (var (db, items) in groups)
                {
                    reading = db;
                    _progress.IsIndeterminate = true;
                    SetStatus($"Lendo a estrutura do banco {db}…");
                    var schema = await MySqlSchema.LoadAsync(host, port, user, pass, db, ct);
                    _progress.IsIndeterminate = false;
                    using var probe = checkData ? new MySqlProbe(host, port, user, pass, db, ct) : null;
                    DataQuery? dataQuery = probe is null ? null : probe.Query;
                    IProgress<int> progress = new Progress<int>(n =>
                    {
                        _progress.Value = n;
                        SetStatus($"Conferindo os scripts com o banco {db}: {n:N0} de {total:N0}…");
                    });
                    // vários scripts ao mesmo tempo: a leitura pela rede é o que demora, e o schema só é lido uma vez por banco
                    await Task.Run(() =>
                    {
                        Parallel.ForEach(items, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, r =>
                        {
                            try { r.Check = ScriptChecker.Check(r.ReadText(), schema, strict, dataQuery); }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { lock (problems) problems.Add($"{r.Name}: {ex.Message}"); }
                            var n = Interlocked.Increment(ref done);
                            if (n % 25 == 0 || n == total) progress.Report(n);
                        });
                        ct.ThrowIfCancellationRequested();
                        _runStore.Apply(_scanServer, db, items);
                        ScriptChecker.MarkRepeated(items);
                    }, ct);
                }
                reading = null;
            }
            _scanDatabases = dbNames;
            _absent = ScriptChecker.MissingTables(_rows);
            _creates = new();
            if (_absent.Count > 0)
            {
                // procura o CREATE TABLE em todas as versoes da pasta, nao so nas marcadas
                _progress.IsIndeterminate = true;
                SetStatus($"Procurando o CREATE TABLE de {_absent.Select(a => a.Table).Distinct(StringComparer.OrdinalIgnoreCase).Count()} tabela(s) ausente(s) em todas as versões…");
                var wanted = _absent.Select(a => a.Table).ToList();
                _creates = await Task.Run(() => ScriptScanner.FindCreates(root, sub, wanted, problems, null, ct), ct);
            }
            _grid.ItemsSource = _rows;
            _view = System.Windows.Data.CollectionViewSource.GetDefaultView(_rows);
            _view.Filter = Matches;
            BuildFilter(keep: false);
            var toRun = _rows.Count(r => r.NeedsRun());
            var text = Summary(dbNames, chosen.Count);
            if (_absent.Count > 0) text += $" {_absent.Count} tabela(s) usada(s) pelos scripts não existe(m) no banco (botão Tabelas ausentes).";
            if (problems.Count > 0) text += Environment.NewLine + string.Join(" | ", problems);
            SetStatus(text);
            _csv.IsEnabled = _rows.Count > 0;
            _csvCmd.IsEnabled = dbNames.Count > 0 && _rows.Count > 0;
            _absentBtn.IsEnabled = _absent.Count > 0;
            _sql.IsEnabled = toRun > 0 || _rows.Any(r => r.HasSuggestions);
            _detail.Text = "";
            SetConfigVisible(false);
            AppLog.Info($"Scripts a rodar: {_rows.Count} em {chosen.Count} versão(ões), {toRun} a rodar, {problems.Count} problema(s).");
            if (_absent.Count > 0) ShowCreates();
        }
        catch (OperationCanceledException)
        {
            _rows = new();
            _grid.ItemsSource = null;
            SetStatus("Varredura cancelada.");
        }
        catch (Exception ex) when (wantsCompare && ex is not IOException)
        {
            AppLog.Warn("Comparação com o banco falhou.", ex);
            SetStatus(reading is null ? "Não foi possível consultar o servidor MySQL: " + ex.Message : "Não foi possível ler o banco " + reading + ": " + ex.Message);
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
        BuildDivergenceFilter(keep);
        if (!keep) _find.Clear();
        ApplyFilter();
    }

    private string? SelectedDivergence => _divFilter.SelectedIndex >= 0 && _divFilter.SelectedIndex < _divKeys.Count ? _divKeys[_divFilter.SelectedIndex] : null;

    /// <summary>Filtro por tipo de divergencia (tipo, tamanho, sinal, NULL/DEFAULT, chave...), com a contagem de scripts de cada um.</summary>
    private void BuildDivergenceFilter(bool keep)
    {
        var current = keep ? SelectedDivergence : null;
        var counts = _rows.SelectMany(r => r.DivergenceKinds).GroupBy(k => k).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).ToList();
        var keys = new List<string?> { null };
        var items = new List<string> { "Divergência: todas" };
        foreach (var g in counts) { keys.Add(g.Key); items.Add($"{g.Key} ({g.Count():N0})"); }
        _divKeys = keys;
        _divFilter.ItemsSource = items;
        var at = keys.IndexOf(current);
        _divFilter.SelectedIndex = at >= 0 ? at : 0;
        _divFilter.IsEnabled = counts.Count > 0;
    }

    private bool Matches(object o)
    {
        if (o is not ScriptRow r) return false;
        if (SelectedDivergence is { } dk && !r.DivergenceKinds.Contains(dk)) return false;
        if (_dangerOnly.IsChecked == true && !r.HasDanger) return false;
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

    private string Summary(IReadOnlyList<string> databases, int versions)
    {
        int N(string st) => _rows.Count(r => r.Status == st);
        if (databases.Count == 0)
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
        return $"{_rows.Count:N0} script(s) em {versions} versão(ões), comparados com {(databases.Count == 1 ? "o banco " + databases[0] : databases.Count + " bancos (" + string.Join(", ", databases) + ")")}: " + string.Join(", ", parts) + ".";
    }

    private List<ScriptRow> RowsOf(string db) => _rows.Where(r => string.Equals(r.Database, db, StringComparison.OrdinalIgnoreCase)).ToList();

    private void MarkRun()
    {
        var groups = _exported.Where(r => r.Database is not null).GroupBy(r => r.Database!, StringComparer.OrdinalIgnoreCase).ToList();
        if (groups.Count == 0) return;
        var count = groups.Sum(g => g.Count());
        var where = groups.Count == 1 ? $"no banco {groups[0].Key}" : $"nos bancos {string.Join(", ", groups.Select(g => g.Key))}";
        var ask = MessageBox.Show(this,
            $"Marcar {count} script(s) como já rodados {where}?{Environment.NewLine}{Environment.NewLine}" +
            "Eles saem das próximas varreduras desse banco. É só um registro neste computador: nada é executado nem alterado no banco.",
            "Marcar como rodados", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (ask != MessageBoxResult.Yes) return;
        try
        {
            foreach (var g in groups)
            {
                _runStore.Mark(_scanServer, g.Key, g.ToList(), DateTime.Now);
                var rows = RowsOf(g.Key);
                _runStore.Apply(_scanServer, g.Key, rows);
                ScriptChecker.MarkRepeated(rows);
            }
            _grid.Items.Refresh();
            BuildFilter(keep: true);
            SetStatus($"{count} script(s) marcado(s) como rodados {where}.");
            AppLog.Info($"Scripts marcados como rodados em {_scanServer} ({where}): {count}.");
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
        if (_grid.SelectedItem is not ScriptRow { RunMark: not null, Database: { } db } row) return;
        try
        {
            _runStore.Unmark(_scanServer, db, row);
            row.RunMark = null;
            ScriptChecker.MarkRepeated(RowsOf(db));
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
        if (_scanDatabases.Count == 0) { SetStatus("O CSV por comando precisa de um banco escolhido (a comparação gera os tipos)."); return; }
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

    private static string SafeName(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    private void ExportSql()
    {
        var problems = new List<string>();
        var include = _incUnverif.IsChecked == true;
        var suggest = _incSuggest.IsChecked == true;
        // um arquivo por banco: cada um abre com o USE do seu banco; versoes sem banco (nao comparadas) vao juntas
        var outputs = new List<(string? Db, byte[] Data)>();
        try
        {
            foreach (var g in _rows.GroupBy(r => r.Database ?? "", StringComparer.OrdinalIgnoreCase))
            {
                var data = ScriptScanner.Combine(g.ToList(), problems, include, g.Key.Length > 0 ? g.Key : null, suggest);
                if (data.Length > 0) outputs.Add((g.Key.Length > 0 ? g.Key : null, data));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus("Não foi possível ler os scripts: " + ex.Message); return; }
        if (outputs.Count == 0)
        {
            SetStatus("Nada a gravar: nenhum script falta rodar" + (suggest ? "." : " (e as sugestões estão desmarcadas)."));
            return;
        }
        var dlg = new SaveFileDialog { Filter = "Script SQL (*.sql)|*.sql", FileName = "scripts_a_rodar.sql" };
        if (outputs.Count > 1) dlg.Title = $"Há {outputs.Count} bancos: será gravado um arquivo por banco (o nome escolhido ganha o nome do banco)";
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var written = new List<string>();
            var basePath = Path.Combine(Path.GetDirectoryName(dlg.FileName) ?? "", Path.GetFileNameWithoutExtension(dlg.FileName));
            foreach (var (db, data) in outputs)
            {
                var file = outputs.Count == 1 ? dlg.FileName : $"{basePath}_{SafeName(db ?? "sem_banco")}.sql";
                File.WriteAllBytes(file, data);
                written.Add(file);
            }
            var done = outputs.Select(o => o.Db ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
            _exported = _rows.Where(r => done.Contains(r.Database ?? "") && r.NeedsRun(include)).ToList();
            _markRun.IsEnabled = _exported.Any(r => r.Database is not null);
            var text = (written.Count == 1 ? $"Gravado em {written[0]}" : $"Gravados {written.Count} arquivos: {string.Join(" | ", written)}") +
                       $" ({_exported.Count} script(s) a rodar" + (suggest ? $", {_rows.Count(r => r.HasSuggestions)} com sugestões" : "") + ").";
            if (problems.Count > 0) text += Environment.NewLine + "Não leu: " + string.Join(" | ", problems);
            SetStatus(text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus("Não foi possível gravar o .sql: " + ex.Message); }
    }
}
