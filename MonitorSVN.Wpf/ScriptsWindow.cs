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
    private readonly CheckBox _suggest = new() { Content = "Sugerir o banco pelo nome da versão", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 0, 0),
        ToolTip = "48.2.30.72 → BANCO_AUTCOM_379_48_02_30_72 (o 379 vem do nome da pasta das versões). Usa o banco sugerido se ele existir no servidor; senão, o banco padrão. A escolha manual de cada versão vale sempre." };
    private readonly CheckBox _strict = new() { Content = "Comparar também NULL e DEFAULT", IsChecked = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 0, 0),
        ToolTip = "Coluna que existe com o tipo certo, mas com NULL/NOT NULL ou DEFAULT diferente do script, passa a divergir. Gera mais divergências: ligue para uma conferência mais rigorosa." };
    private readonly CheckBox _checkData = new() { Content = "Conferir INSERT/UPDATE/DELETE com SELECT", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 0, 0),
        ToolTip = "Consulta os dados do banco (só SELECT, em sessão somente leitura) para saber se um INSERT, UPDATE ou DELETE simples já foi aplicado. INSERT pela chave primária; UPDATE e DELETE contando as linhas que ainda não estão no estado pedido. O que não dá para entender com segurança continua não verificável. Deixa a varredura mais lenta." };
    private readonly CheckBox _dangerOnly = new() { Content = "Só com comandos destrutivos", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
        ToolTip = "Mostra só os scripts que ainda têm DROP TABLE/COLUMN, DELETE, TRUNCATE ou UPDATE sem WHERE para rodar." };
    private readonly ComboBox _divFilter = new() { Width = 250, Height = 30, Margin = new Thickness(8, 0, 0, 0), ToolTip = "Filtra os scripts que têm divergência de um tipo (tipo, tamanho, sinal, NULL/DEFAULT, chave...)." };
    private List<string?> _divKeys = new() { null };
    private List<MissingTable> _absent = new();
    private List<TableCreate> _creates = new();
    private readonly TextBox _dHost = new() { Width = 130, Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _dPort = new() { Width = 70, Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _dDb = new() { Width = 120, Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _dUser = new() { Width = 110, Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly PasswordBox _dPass = new() { Width = 120, Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ComboBox _dVersion = new() { Width = 170, Height = 32, IsEditable = true,
        ToolTip = "Versão do DDL no Diário (scrger.SCR_VERSAO), ex.: 48.2.30.72. Carregar versões lista as que existem." };
    private readonly TextBox _dReq = new() { Width = 90, Height = 32, VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "Opcional: código do requisito (PEN_CODIGO, o mesmo da aba Scripts DDL da Alteração). Preenchido, confere só ele; a versão do DDL pode ficar vazia." };
    private readonly Button _dLoad = new() { Content = "Carregar versões", Height = 32, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _dCheck = new() { Content = "Conferir requisitos do Diário", Height = 32, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0),
        ToolTip = "Lê no Diário os campos novos dos requisitos da versão e confere com o banco modelo. Só leitura: gera os ALTER TABLE para você rodar." };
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
    private TabControl _cfgTabs = new();
    private readonly Border _mysqlBadge = NewBadge();
    private readonly Border _diarioBadge = NewBadge();
    private string _mysqlState = "";
    private string _diarioState = "";
    private readonly DataGrid _grid = ResumoWindow.NewGrid(double.PositiveInfinity);
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button _scan = new() { Content = "Varrer", Width = 110, Height = 34, IsDefault = true };
    private readonly MenuItem _incUnverif = new() { Header = "Incluir no .sql os comandos que não dá para conferir", IsCheckable = true, IsChecked = true, StaysOpenOnClick = true,
        ToolTip = "INSERT, UPDATE e outros comandos que não dá para conferir pela estrutura do banco. Vão numa seção própria, no fim do arquivo, para você revisar." };
    private readonly MenuItem _incSuggest = new() { Header = "Incluir sugestões para o que diverge (revise)", IsCheckable = true, IsChecked = false, StaysOpenOnClick = true,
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
    private readonly MenuItem _csvCmd = new() { Header = "CSV por comando", IsEnabled = false,
        ToolTip = "Uma linha por comando, com o tipo que o script pede e o que o banco tem. Serve para investigar divergências em planilha." };
    private System.ComponentModel.ICollectionView? _view;
    private readonly MenuItem _csv = new() { Header = "CSV dos scripts (o que está na tabela)", IsEnabled = false };
    private readonly Button _sql = new() { Content = "Gerar .sql único", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
    private List<ScriptRow> _rows = new();
    private CancellationTokenSource? _cts;
    private readonly Button _export = new() { Content = "Exportar ▾", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0),
        ToolTip = "CSV dos scripts, CSV por comando (uma linha por comando) ou o .sql único." };
    private readonly Button _sqlOpts = new() { Content = "Opções do .sql ▾", Height = 34, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 0),
        ToolTip = "O que entra no .sql único: comandos não verificáveis e sugestões para o que diverge." };
    private readonly Button _filtersBtn = new() { Height = 30, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 12, 0),
        ToolTip = "Filtrar por situação, tipo de divergência ou só os comandos destrutivos." };
    private readonly Button _clearFilters = new() { Content = "Limpar filtros", Height = 30, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0) };
    private readonly StackPanel _filterRow = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
    private readonly Button _optToggle = new() { HorizontalAlignment = HorizontalAlignment.Left, Height = 26, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 10, 0, 0) };
    private readonly StackPanel _optPanel = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _selName = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 12, 0) };
    private readonly StackPanel _cards = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed };
    private readonly Dictionary<string, (Border Box, TextBlock Count)> _cardMap = new();

    public ScriptsWindow(Window owner, AppSettings settings, Action save, ScriptsRunStore runStore)
    {
        _runStore = runStore;
        _settings = settings;
        _save = save;
        // nao passa da tela (notebook de 768 px) e fecha com Esc; janela independente, por isso aparece na barra de tarefas
        UiKit.StyleTool(this, "Scripts a rodar", 1000, 900, 820, 620);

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
        _dHost.Text = settings.DiarioHost;
        _dPort.Text = settings.DiarioPort.ToString();
        _dDb.Text = settings.DiarioDatabase;
        _dUser.Text = settings.DiarioUser;
        _dPass.Password = settings.DiarioPassword;
        _dVersion.Text = settings.DiarioVersion;
        _dLoad.Click += async (_, _) => await LoadDiarioVersionsAsync();
        _dVersion.DropDownOpened += async (_, _) => { if (_dVersion.Items.Count == 0 && !string.IsNullOrWhiteSpace(_dUser.Text)) await LoadDiarioVersionsAsync(); };
        _dCheck.Click += async (_, _) => await CheckDiarioAsync();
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

        // Situacao como etiqueta colorida (cor + texto), igual ao Status da lista principal
        var pillBorder = new FrameworkElementFactory(typeof(Border), "Pill");
        pillBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        pillBorder.SetValue(Border.PaddingProperty, new Thickness(10, 1, 10, 1));
        pillBorder.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        pillBorder.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        pillBorder.SetResourceReference(Border.BackgroundProperty, "NeutralSoftBrush");
        var pillText = new FrameworkElementFactory(typeof(TextBlock), "Label");
        pillText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(ScriptRow.Status)));
        pillText.SetValue(TextBlock.FontSizeProperty, 11.5);
        pillText.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        pillText.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        pillBorder.AppendChild(pillText);
        var pillTemplate = new DataTemplate { VisualTree = pillBorder };
        void Tint(string status, string fg, string bg)
        {
            var t = new DataTrigger { Binding = new System.Windows.Data.Binding(nameof(ScriptRow.Status)), Value = status };
            t.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(bg), "Pill"));
            t.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension(fg), "Label"));
            pillTemplate.Triggers.Add(t);
        }
        Tint("Rodar", "WarningBrush", "WarningSoftBrush");
        Tint("Não verificável", "WarningBrush", "WarningSoftBrush");
        Tint("Divergente", "DangerBrush", "DangerSoftBrush");
        Tint("Tabela ausente", "DangerBrush", "DangerSoftBrush");
        Tint("Já aplicado", "SuccessBrush", "SuccessSoftBrush");
        Tint("Já rodado", "SuccessBrush", "SuccessSoftBrush");
        _grid.Columns.Add(new DataGridTemplateColumn { Header = "Situação", CellTemplate = pillTemplate, Width = 150, SortMemberPath = nameof(ScriptRow.Status) });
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
        close.Click += (_, _) => Close();   // IsCancel so fecha janela de dialogo; esta e independente (Show)
        // menus: exportar e opcoes do .sql (so abrem ao clicar)
        var exportMenu = new ContextMenu();
        exportMenu.Items.Add(_csv);
        exportMenu.Items.Add(_csvCmd);
        _export.Click += (_, _) => { exportMenu.PlacementTarget = _export; exportMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top; exportMenu.IsOpen = true; };
        var sqlMenu = new ContextMenu();
        sqlMenu.Items.Add(_incUnverif);
        sqlMenu.Items.Add(_incSuggest);
        _sqlOpts.Click += (_, _) => { sqlMenu.PlacementTarget = _sqlOpts; sqlMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top; sqlMenu.IsOpen = true; };
        _sql.Content = "Gerar .sql único";
        _sql.SetResourceReference(StyleProperty, "PrimaryButton");

        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(_scan);
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        // lote: o que fazer com o resultado da varredura; o principal (Gerar .sql) por ultimo, antes de Fechar
        right.Children.Add(_markRun);
        right.Children.Add(_export);
        right.Children.Add(_sqlOpts);
        right.Children.Add(_sql);
        var sep = new Border { Width = 1, Margin = new Thickness(4, 4, 12, 4) };
        sep.SetResourceReference(Border.BackgroundProperty, "BorderBrush");
        right.Children.Add(sep);
        right.Children.Add(close);
        var buttons = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 1);
        buttons.Children.Add(left);
        buttons.Children.Add(right);
        ExplainDisabled(_sql, "faça uma varredura primeiro");
        ExplainDisabled(_markRun, "faça uma varredura com scripts a rodar");
        ExplainDisabled(_open, "selecione um script na tabela");
        ExplainDisabled(_copy, "selecione um script que ainda tenha comando a rodar");
        ExplainDisabled(_unmark, "selecione um script já marcado como rodado");

        // acoes do script selecionado ficam junto do detalhe
        foreach (var b in new[] { _open, _copy, _unmark }) { b.Height = 28; b.Padding = new Thickness(12, 0, 12, 0); b.Margin = new Thickness(0, 0, 8, 0); }
        _unmark.Content = "Desmarcar como rodado";
        _selName.Text = "Script selecionado: nenhum";
        _selName.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var detailBar = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        detailBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        detailBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var detailBtns = new StackPanel { Orientation = Orientation.Horizontal };
        detailBtns.Children.Add(_open);
        detailBtns.Children.Add(_copy);
        detailBtns.Children.Add(_unmark);
        Grid.SetColumn(detailBtns, 1);
        detailBar.Children.Add(_selName);
        detailBar.Children.Add(detailBtns);

        TextBlock Lbl(string t, double top = 0)
        {
            var l = new TextBlock { Text = t, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 4) };
            l.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            return l;
        }

        // ---- Versoes
        var pageVersions = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        pageVersions.Children.Add(Lbl("Pasta das versões (cada subpasta é uma versão)"));
        pageVersions.Children.Add(rootRow);
        pageVersions.Children.Add(Lbl("Versões a varrer (o combo de cada uma escolhe o banco; automático = sugerido pelo nome)", 10));
        pageVersions.Children.Add(_folders);
        pageVersions.Children.Add(marks);

        // ---- MySQL (banco modelo)
        _db.Width = double.NaN;
        var pageMySql = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        pageMySql.Children.Add(PageHeader("Compara os ADD de coluna com o banco modelo. Opcional; só lê a estrutura.", _mysqlBadge));
        pageMySql.Children.Add(Row((Field("Servidor", _host), 3), (Field("Porta", _port), 1)));
        pageMySql.Children.Add(Row((Field("Usuário", _user), 1), (Field("Senha", PasswordField(_pass, "MySQL")), 1)));
        pageMySql.Children.Add(Row((Field("Banco padrão", _db, "Usado nas versões sem banco próprio e sem sugestão."), 3), (Field(" ", _connect), 0)));

        // ---- Diario
        _dVersion.Width = double.NaN;
        var pageDiario = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        pageDiario.Children.Add(PageHeader("Campos novos dos requisitos que faltam no banco modelo. Opcional; só leitura.", _diarioBadge));
        pageDiario.Children.Add(Row((Field("Servidor", _dHost), 3), (Field("Porta", _dPort), 1)));
        pageDiario.Children.Add(Row((Field("Banco", _dDb), 1), (Field("Usuário", _dUser), 1)));
        pageDiario.Children.Add(Row((Field("Senha", PasswordField(_dPass, "Diário")), 1), (Field("Versão do DDL", _dVersion), 1), (Field(" ", _dLoad), 0)));
        pageDiario.Children.Add(Row((Field("Requisito (opcional)", _dReq), 1), (Field(" ", _dCheck), 0)));

        var cfgTabs = new TabControl();
        cfgTabs.SetResourceReference(StyleProperty, "PageTabs");
        cfgTabs.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "PageTab");
        cfgTabs.Items.Add(new TabItem { Header = "Versões", Content = pageVersions });
        cfgTabs.Items.Add(new TabItem { Header = "MySQL (banco modelo)", Content = pageMySql });
        cfgTabs.Items.Add(new TabItem { Header = "Diário", Content = pageDiario });
        _cfgTabs = cfgTabs;
        var top = new StackPanel();
        top.Children.Add(cfgTabs);
        _optPanel.Children.Add(_suggest);
        _optPanel.Children.Add(_strict);
        _optPanel.Children.Add(_checkData);
        _optToggle.Content = "▸ Opções de conferência";
        _optToggle.Click += (_, _) =>
        {
            var open = _optPanel.Visibility != Visibility.Visible;
            _optPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            _optToggle.Content = open ? "▾ Opções de conferência" : "▸ Opções de conferência";
        };
        top.Children.Add(_optToggle);
        top.Children.Add(_optPanel);

        var root = new Grid { Margin = new Thickness(20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                          // 0 configuracao
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                          // 1 cards de resumo
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                          // 2 filtro e busca
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 110 });   // 3 tabela (2/3: o detalhe so precisa de espaco quando ha um script selecionado)
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                          // 4 divisor
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                          // 5 acoes do script selecionado
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 130 });   // 6 detalhe
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                          // 7 progresso e status
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                          // 8 botoes

        // a configuracao rola quando a janela e baixa e recolhe depois da varredura, para a tabela ficar com o espaco
        _topScroll = new ScrollViewer { Content = top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };
        // reserva o espaco fixo (filtro, divisor, status, botoes) + minimos da tabela e do detalhe; o resto e da configuracao
        SizeChanged += (_, _) => _topScroll.MaxHeight = Math.Max(120, ActualHeight - 40 - 36 - 540);
        _cfgToggle.Content = _cfgText;
        _cfgToggle.Click += (_, _) => SetConfigVisible(_topScroll.Visibility != Visibility.Visible);
        var config = new StackPanel();
        config.Children.Add(_cfgToggle);
        config.Children.Add(_topScroll);

        var findLbl = new TextBlock { Text = "Buscar", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        findLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _shown.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _absentBtn.Height = 30; _absentBtn.Padding = new Thickness(12, 0, 12, 0); _absentBtn.Margin = new Thickness(12, 0, 0, 0);
        var filterBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        filterBar.Children.Add(_filtersBtn);
        filterBar.Children.Add(findLbl);
        filterBar.Children.Add(_find);
        filterBar.Children.Add(_shown);
        filterBar.Children.Add(_absentBtn);
        var showLbl = new TextBlock { Text = "Situação", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        showLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _filterRow.Children.Add(showLbl);
        _filterRow.Children.Add(_filter);
        _filterRow.Children.Add(_divFilter);
        _filterRow.Children.Add(_dangerOnly);
        _filterRow.Children.Add(_clearFilters);
        _filtersBtn.Click += (_, _) =>
        {
            _filterRow.Visibility = _filterRow.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            UpdateFilterButton();
        };
        _clearFilters.Click += (_, _) =>
        {
            _dangerOnly.IsChecked = false;
            if (_divFilter.Items.Count > 0) _divFilter.SelectedIndex = 0;
            if (_filter.Items.Count > 0) _filter.SelectedIndex = 0;
            ApplyFilter();
        };
        BuildCards();
        UpdateFilterButton();
        var filterArea = new StackPanel();
        filterArea.Children.Add(_cards);
        filterArea.Children.Add(filterBar);
        filterArea.Children.Add(_filterRow);

        var splitter = new GridSplitter
        {
            Height = 6, Margin = new Thickness(0, 6, 0, 6), HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext, ResizeDirection = GridResizeDirection.Rows, Cursor = Cursors.SizeNS,
            ToolTip = "Arraste para dar mais espaço à tabela ou aos detalhes"
        };
        splitter.SetResourceReference(BackgroundProperty, "BorderBrush");

        _status.Margin = new Thickness(0);
        _status.VerticalAlignment = VerticalAlignment.Center;
        _cancel.Margin = new Thickness(12, 0, 0, 0);
        _cancel.Height = 28;
        DockPanel.SetDock(_cancel, Dock.Right);
        var statusRow = new DockPanel { LastChildFill = true };
        statusRow.Children.Add(_cancel);
        statusRow.Children.Add(_status);
        _progress.Margin = new Thickness(0, 0, 0, 6);
        var statusInner = new StackPanel();
        statusInner.Children.Add(_progress);
        statusInner.Children.Add(statusRow);
        var statusPanel = new Border { Child = statusInner, Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 10, 0, 0), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
        statusPanel.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
        statusPanel.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_status, System.Windows.Automation.AutomationLiveSetting.Polite);

        Grid.SetRow(config, 0);
        Grid.SetRow(filterArea, 1);
        Grid.SetRow(_grid, 3);
        _grid.Margin = new Thickness(0);
        Grid.SetRow(splitter, 4);
        Grid.SetRow(detailBar, 5);
        Grid.SetRow(_detail, 6);
        Grid.SetRow(statusPanel, 7);
        Grid.SetRow(buttons, 8);
        root.Children.Add(config);
        root.Children.Add(filterArea);
        root.Children.Add(_grid);
        root.Children.Add(splitter);
        root.Children.Add(detailBar);
        root.Children.Add(_detail);
        root.Children.Add(statusPanel);
        root.Children.Add(buttons);
        Content = root;

        SetConfigVisible(true);
        UpdateMySqlBadge();
        SetDiarioState(string.IsNullOrWhiteSpace(_dHost.Text) ? "Sem servidor" : "Não conectado", "none");
        _grid.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || _grid.SelectedItem is not ScriptRow) return;
            e.Handled = true;   // Enter abre o script (antes disparava o Varrer, que e o botao padrao)
            OpenScript();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { _find.Focus(); _find.SelectAll(); e.Handled = true; }
        };
        foreach (var (el, name) in new (DependencyObject, string)[]
        {
            (_root, "Pasta das versões"), (_sub, "Subpasta dos scripts em cada versão"), (_folders, "Versões a varrer"),
            (_host, "Servidor MySQL"), (_port, "Porta do MySQL"), (_user, "Usuário do MySQL"), (_db, "Banco padrão"), (_connect, "Conectar ao MySQL"),
            (_dHost, "Servidor do Diário"), (_dPort, "Porta do Diário"), (_dDb, "Banco do Diário"), (_dUser, "Usuário do Diário"),
            (_dVersion, "Versão do DDL"), (_dReq, "Requisito"), (_dLoad, "Carregar versões do Diário"), (_dCheck, "Conferir requisitos do Diário"),
            (_find, "Buscar scripts"), (_filter, "Filtrar por situação"), (_divFilter, "Filtrar por tipo de divergência"), (_grid, "Scripts encontrados"),
            (_detail, "Detalhe do script selecionado"), (_scan, "Varrer"), (_cancel, "Cancelar a varredura"), (_sql, "Gerar .sql único"),
            (_markRun, "Marcar como rodados"), (_export, "Exportar"), (_sqlOpts, "Opções do .sql"), (_open, "Abrir script"), (_copy, "Copiar comandos"),
            (_unmark, "Desmarcar como rodado"), (_absentBtn, "Tabelas ausentes"), (_filtersBtn, "Filtros"), (_clearFilters, "Limpar filtros"),
        })
            System.Windows.Automation.AutomationProperties.SetName(el, name);
        Loaded += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_root.Text)) LoadFolders();
            SetStatus(SelectedDatabase is { } saved
                ? $"Banco modelo: {saved} (salvo). Marque as versões e clique em Varrer; use Conectar só para trocar de banco."
                : "Informe a pasta das versões, marque as que entram e clique em Varrer.");
        };
        Closed += (_, _) => { _cts?.Cancel(); Persist(); };
    }


    // ---------------------------------------------------------------- blocos de tela (campos com rotulo, selos, senha)

    private static Border NewBadge()
    {
        var t = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.SemiBold };
        return new Border { Child = t, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 2, 10, 2), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
    }

    /// <summary>Selo de estado do servidor: "Não conectado", "✓ Conectado…" ou "✗ Falhou".</summary>
    private static void SetBadge(Border badge, string text, string kind)
    {
        var (fg, bg) = kind switch { "ok" => ("SuccessBrush", "SuccessSoftBrush"), "bad" => ("DangerBrush", "DangerSoftBrush"), _ => ("TextMutedBrush", "NeutralSoftBrush") };
        var t = (TextBlock)badge.Child;
        t.Text = text;
        t.SetResourceReference(TextBlock.ForegroundProperty, fg);
        badge.SetResourceReference(Border.BackgroundProperty, bg);
        System.Windows.Automation.AutomationProperties.SetName(badge, "Estado: " + text);
    }

    private static UIElement PageHeader(string text, Border badge)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var hint = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        Grid.SetColumn(badge, 1);
        g.Children.Add(hint);
        g.Children.Add(badge);
        return g;
    }

    /// <summary>Campo com o rotulo em cima (e ajuda opcional embaixo); o controle ocupa a largura da coluna.</summary>
    private static StackPanel Field(string label, FrameworkElement control, string? hint = null)
    {
        control.Width = double.NaN;
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        var l = new TextBlock { Text = label, FontSize = 12, Margin = new Thickness(0, 8, 0, 4) };
        l.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var sp = new StackPanel();
        sp.Children.Add(l);
        sp.Children.Add(control);
        if (hint is not null)
        {
            var h = new TextBlock { Text = hint, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            h.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            sp.Children.Add(h);
        }
        return sp;
    }

    /// <summary>Linha de colunas: peso &gt; 0 = proporcional; 0 = largura do conteudo.</summary>
    private static Grid Row(params (UIElement El, double Weight)[] cols)
    {
        var g = new Grid();
        for (var i = 0; i < cols.Length; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = cols[i].Weight > 0 ? new GridLength(cols[i].Weight, GridUnitType.Star) : GridLength.Auto });
            if (cols[i].El is FrameworkElement fe) fe.Margin = new Thickness(0, fe.Margin.Top, i < cols.Length - 1 ? 10 : 0, fe.Margin.Bottom);
            Grid.SetColumn(cols[i].El, i);
            g.Children.Add(cols[i].El);
        }
        return g;
    }

    /// <summary>Campo de senha com botao de olho para mostrar/ocultar. A senha segue guardada como antes: so muda o que se ve na tela.</summary>
    private static Grid PasswordField(PasswordBox pb, string what)
    {
        pb.Width = double.NaN;
        var plain = new TextBox { Height = 32, VerticalContentAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        var eye = new System.Windows.Controls.Primitives.ToggleButton
        {
            Content = "\uE7B3", FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets"), Width = 32, Height = 32, MinHeight = 0,
            Padding = new Thickness(0), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Mostrar a senha",
        };
        System.Windows.Automation.AutomationProperties.SetName(eye, "Mostrar a senha do " + what);
        System.Windows.Automation.AutomationProperties.SetName(pb, "Senha do " + what);
        System.Windows.Automation.AutomationProperties.SetName(plain, "Senha do " + what + " (visível)");
        void Sync()
        {
            var show = eye.IsChecked == true;
            if (show) plain.Text = pb.Password; else pb.Password = plain.Text;
            plain.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            pb.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            eye.ToolTip = show ? "Ocultar a senha" : "Mostrar a senha";
        }
        eye.Checked += (_, _) => Sync();
        eye.Unchecked += (_, _) => Sync();
        plain.TextChanged += (_, _) => { if (plain.Visibility == Visibility.Visible) pb.Password = plain.Text; };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(eye, 1);
        g.Children.Add(pb);
        g.Children.Add(plain);
        g.Children.Add(eye);
        return g;
    }

    /// <summary>Quando o botao esta desabilitado, o tooltip diz o motivo (e o que fazer).</summary>
    private static void ExplainDisabled(Button b, string why)
    {
        var normal = b.ToolTip as string ?? "";
        void Apply() => b.ToolTip = b.IsEnabled || why.Length == 0 ? (normal.Length == 0 ? null : normal) : (normal.Length == 0 ? why : normal + "\n(Indisponível agora: " + why + ")");
        b.IsEnabledChanged += (_, _) => Apply();
        Apply();
    }

    private void UpdateMySqlBadge()
    {
        if (string.IsNullOrWhiteSpace(_host.Text)) { _mysqlState = "sem servidor"; SetBadge(_mysqlBadge, "Sem servidor", "none"); return; }
        if (_mysqlState.Length == 0) { _mysqlState = "não conectado"; SetBadge(_mysqlBadge, "Não conectado", "none"); }
    }

    private void SetMySqlState(string text, string kind) { _mysqlState = text; SetBadge(_mysqlBadge, text, kind); }
    private void SetDiarioState(string text, string kind) { _diarioState = text; SetBadge(_diarioBadge, text, kind); }

    /// <summary>Cards de resumo no topo: um por situacao; clicar filtra a tabela, clicar de novo mostra todos.</summary>
    private void BuildCards()
    {
        void Add(string? status, string label, string brush)
        {
            var count = new TextBlock { FontSize = 20, FontWeight = FontWeights.SemiBold, Text = "0" };
            count.SetResourceReference(TextBlock.ForegroundProperty, brush);
            var text = new TextBlock { Text = label, FontSize = 11 };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            var inner = new StackPanel();
            inner.Children.Add(count);
            inner.Children.Add(text);
            var box = new Border { Child = inner, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
                ToolTip = status is null ? "Mostrar todos os scripts" : $"Mostrar só: {label}" };
            box.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            box.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
            box.MouseLeftButtonUp += (_, _) => PickStatus(status);
            _cardMap[status ?? ""] = (box, count);
            _cards.Children.Add(box);
        }
        Add(null, "Todos", "TextBrush");
        Add("Rodar", "A rodar", "WarningBrush");
        Add("Tabela ausente", "Tabela ausente", "DangerBrush");
        Add("Divergente", "Divergentes", "DangerBrush");
        Add("Não verificável", "Não verificáveis", "WarningBrush");
        Add("Já aplicado", "Já aplicados", "SuccessBrush");
        Add("Já rodado", "Já rodados", "SuccessBrush");
        Add(DangerKey, "Destrutivos", "DangerBrush");
    }

    private const string DangerKey = "!destrutivo";

    private void PickStatus(string? status)
    {
        if (_rows.Count == 0) return;
        if (status == DangerKey)
        {
            _dangerOnly.IsChecked = _dangerOnly.IsChecked != true;
            ApplyFilter();
            return;
        }
        var at = status is null || SelectedStatus == status ? 0 : _filterKeys.IndexOf(status);
        if (at < 0) return;
        _filter.SelectedIndex = at;
    }

    private void UpdateCards()
    {
        _cards.Visibility = _rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (key, (box, count)) in _cardMap)
        {
            var n = key.Length == 0 ? _rows.Count : key == DangerKey ? _rows.Count(r => r.HasDanger) : _rows.Count(r => r.Status == key);
            count.Text = n.ToString("N0");
            var on = key.Length == 0 ? SelectedStatus is null : key == DangerKey ? _dangerOnly.IsChecked == true : SelectedStatus == key;
            System.Windows.Automation.AutomationProperties.SetName(box, $"Filtro {(key.Length == 0 ? "Todos" : ((TextBlock)((StackPanel)box.Child).Children[1]).Text)}: {n}{(on ? " (ativo)" : "")}");
            box.SetResourceReference(Border.BorderBrushProperty, on ? "PrimaryBrush" : "BorderBrush");
            box.BorderThickness = new Thickness(on ? 2 : 1);
            box.Opacity = n == 0 && key.Length > 0 ? 0.5 : 1;
        }
    }

    private void UpdateFilterButton()
    {
        var active = (SelectedStatus is not null ? 1 : 0) + (SelectedDivergence is not null ? 1 : 0) + (_dangerOnly.IsChecked == true ? 1 : 0);
        var open = _filterRow.Visibility == Visibility.Visible;
        _filtersBtn.Content = $"Filtros{(active > 0 ? $" ({active})" : "")} {(open ? "▴" : "▾")}";
        _clearFilters.IsEnabled = active > 0;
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
        combo.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding(nameof(FolderItem.DatabaseChoice)) { StringFormat = "Banco desta versão: {0}\r\nAutomático = sugerido pelo nome da versão (se existir) ou o banco padrão." });
        var stack = new FrameworkElementFactory(typeof(StackPanel));
        stack.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 2, 2, 4));
        stack.SetValue(FrameworkElement.WidthProperty, 300.0);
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
        _selName.Text = row is null ? "Script selecionado: nenhum" : "Script selecionado: " + row.Name;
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

    private int DiarioPort => int.TryParse(_dPort.Text.Trim(), out var p) && p is > 0 and < 65536 ? p : 48658;

    private async Task LoadDiarioVersionsAsync()
    {
        _dLoad.IsEnabled = false;
        SetStatus("Lendo as versões no Diário…");
        try
        {
            var list = await DiarioSource.ListVersionsAsync(_dHost.Text, DiarioPort, _dUser.Text, _dPass.Password, _dDb.Text, CancellationToken.None);
            var keep = _dVersion.Text.Trim();
            _dVersion.ItemsSource = list;
            // mantem o que estava; senao a versao marcada na lista de pastas (se existir no Diario); senao a mais recente
            var marked = Items.Where(i => i.Checked).Select(i => i.Name).FirstOrDefault(n => list.Contains(n, StringComparer.OrdinalIgnoreCase));
            _dVersion.Text = keep.Length > 0 ? keep : marked ?? list.FirstOrDefault() ?? "";
            SetDiarioState($"✓ Conectado · {list.Count} versão(ões)", "ok");
            SetStatus($"{list.Count} versão(ões) de DDL no Diário.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or MySqlConnector.MySqlException or IOException)
        {
            AppLog.Warn("Diário: não foi possível ler as versões.", ex);
            SetDiarioState("✗ Falhou", "bad");
            SetStatus("Não foi possível ler o Diário: " + ex.Message);
        }
        finally { _dLoad.IsEnabled = true; }
    }

    /// <summary>
    /// Le no Diario os campos novos dos requisitos da versao, confere com o banco modelo e avisa em duas mensagens:
    /// primeiro o resumo, depois (se o usuario quiser) os ALTER TABLE. So leitura: nada e executado em nenhum banco.
    /// </summary>
    private async Task CheckDiarioAsync()
    {
        int? req = null;
        if (_dReq.Text.Trim().Length > 0)
        {
            if (!int.TryParse(_dReq.Text.Trim(), out var r) || r <= 0) { SetStatus("O requisito deve ser o número do requisito (ex.: 474378)."); return; }
            req = r;
        }
        // sem requisito: precisa da versao; carrega sozinho (nao precisa clicar em Carregar versões antes)
        if (req is null && _dVersion.Text.Trim().Length == 0) await LoadDiarioVersionsAsync();
        var version = _dVersion.Text.Trim();
        if (req is null && version.Length == 0) { SetStatus("Informe a versão do DDL do Diário (ex.: 48.2.30.72), use Carregar versões ou informe um requisito."); return; }
        var scope = req is { } rq ? $"Requisito {rq}" + (version.Length > 0 ? $" (versão {version})" : "") : $"Versão {version}";
        if (string.IsNullOrWhiteSpace(_host.Text)) { SetStatus("Informe o servidor MySQL do banco modelo."); return; }
        _dCheck.IsEnabled = false;
        Mouse.OverrideCursor = Cursors.AppStarting;
        string stage = "Diário";
        try
        {
            SetStatus($"Lendo no Diário: {scope}…");
            var fields = await DiarioSource.LoadFieldsAsync(_dHost.Text, DiarioPort, _dUser.Text, _dPass.Password, _dDb.Text, version, CancellationToken.None, req);
            SetConfigVisible(false);
            if (fields.Count == 0)
            {
                SetStatus($"{scope}: nada encontrado no Diário (sem campos em scrger/scrcam).");
                MessageBox.Show(this, $"{scope}: o Diário não tem alteração de campos (scrger/scrcam) para esse filtro.", "Diário", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            stage = "banco modelo";
            var available = await MySqlSchema.ListDatabasesAsync(_host.Text, PortValue, _user.Text, _pass.Password, CancellationToken.None);
            var db = (_suggest.IsChecked == true ? ScriptScanner.SuggestDatabase(_root.Text, version, available) : null) ?? SelectedDatabase;
            if (db is null) { SetStatus("Escolha o banco padrão (ou deixe a sugestão pelo nome achar o banco da versão)."); return; }
            SetStatus($"Lendo a estrutura do banco {db}…");
            var schema = await MySqlSchema.LoadAsync(_host.Text, PortValue, _user.Text, _pass.Password, db, CancellationToken.None);
            var checks = DiarioChecker.Check(fields, schema);
            SetDiarioState("✓ Conferido", "ok");
            SetStatus($"Diário: {scope} conferido com o banco {db}.");
            var missing = checks.Count(c => c.State is DiarioState.Missing or DiarioState.TableAbsent);
            var summary = DiarioChecker.Summary(checks, scope, db);
            if (missing == 0)
            {
                MessageBox.Show(this, summary + "\r\nNenhum campo falta no banco modelo.", "Diário", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            // 1a mensagem: resumo
            var ask = MessageBox.Show(this, summary + "\r\nVer os comandos ALTER TABLE para criar o que falta?\r\n(O app não altera o banco: você roda os comandos.)",
                "Diário: campos que faltam", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            // 2a mensagem: os comandos
            if (ask == MessageBoxResult.Yes) ShowTextWindow($"Diário: {scope} — campos que faltam no {db}", DiarioChecker.Commands(checks, scope, db), req is { } q ? $"diario_req_{q}.sql" : $"diario_{version}_campos.sql");
        }
        catch (Exception ex) when (ex is InvalidOperationException or MySqlConnector.MySqlException or IOException)
        {
            AppLog.Warn("Conferência com o Diário falhou.", ex);
            SetStatus($"Não foi possível conferir ({stage}): " + ex.Message);
        }
        finally { Mouse.OverrideCursor = null; _dCheck.IsEnabled = true; }
    }

    private void ShowAbsent()
    {
        _grid.SelectedItem = null;
        _detail.Text = ScriptChecker.DescribeMissingTables(_absent, _creates);
        if (_absent.Count > 0) ShowCreates();
    }

    /// <summary>Alerta com o CREATE TABLE (achado em qualquer versao) de cada tabela que falta no banco.</summary>
    private void ShowCreates() => ShowTextWindow("Tabelas ausentes: CREATE TABLE encontrados", ScriptScanner.DescribeCreates(_absent, _creates), "tabelas_ausentes.sql");

    private void ShowTextWindow(string title, string text, string fileName)
    {
        var win = new Window
        {
            Title = title, Owner = this, Width = 900, Height = 640,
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
        close.Click += (_, _) => win.Close();
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(text); copy.Content = "Copiado"; }
            catch (System.Runtime.InteropServices.ExternalException) { copy.Content = "Não copiou"; }
        };
        save.Click += (_, _) =>
        {
            var dlg = new SaveFileDialog { Filter = "Script SQL (*.sql)|*.sql", FileName = fileName };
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

    private void SetStatus(string text)
    {
        _status.Text = text;
        // erro em vermelho: antes era o mesmo cinza do resto e passava despercebido
        var error = text.StartsWith("Não foi possível", StringComparison.Ordinal) || text.StartsWith("A pasta não existe", StringComparison.Ordinal);
        var warn = !error && text.Contains("destrutiv", StringComparison.OrdinalIgnoreCase);
        _status.SetResourceReference(TextBlock.ForegroundProperty, error ? "DangerBrush" : warn ? "WarningBrush" : "TextMutedBrush");
    }

    /// <summary>Mostra ou recolhe a configuracao; recolhida, o botao resume pasta, versoes marcadas e banco.</summary>
    private void SetConfigVisible(bool visible)
    {
        _topScroll.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible) _topScroll.ScrollToTop();
        if (visible) { _cfgText.Text = "▾ Configuração (recolher)"; return; }
        var root = string.IsNullOrWhiteSpace(_root.Text) ? "sem pasta" : _root.Text.Trim();
        var db = SelectedDatabase is { } d ? "banco " + d : "sem comparar com o banco";
        var my = string.IsNullOrWhiteSpace(_host.Text) ? "MySQL: sem servidor" : $"MySQL {_host.Text.Trim()}" + (_mysqlState.StartsWith('✓') ? " ✓" : _mysqlState.StartsWith('✗') ? " ✗" : "");
        var di = string.IsNullOrWhiteSpace(_dHost.Text) ? "Diário: sem servidor" : $"Diário {_dHost.Text.Trim()}" + (_diarioState.StartsWith('✓') ? " ✓" : _diarioState.StartsWith('✗') ? " ✗" : "");
        _cfgText.Text = $"▸ Configuração (clique para abrir): {root} · {Items.Count(i => i.Checked)} versão(ões) · {db} · {my} · {di}";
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
            SetMySqlState($"✓ Conectado · {dbs.Count} banco(s)", "ok");
            SetStatus($"Conectado. {dbs.Count} banco(s): escolha o banco modelo da versão e clique em Varrer.");
        }
        catch (Exception ex)
        {
            AppLog.Warn("Conexão com o MySQL falhou.", ex);
            SetMySqlState("✗ Falhou", "bad");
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
        _settings.DiarioHost = _dHost.Text.Trim();
        _settings.DiarioPort = int.TryParse(_dPort.Text.Trim(), out var dp) && dp is > 0 and < 65536 ? dp : 48658;
        _settings.DiarioDatabase = _dDb.Text.Trim();
        _settings.DiarioUser = _dUser.Text.Trim();
        _settings.DiarioPassword = _dPass.Password;
        _settings.DiarioVersion = _dVersion.Text.Trim();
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
        _cards.Visibility = Visibility.Collapsed;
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
            // so abre o alerta sozinho quando ha tabela comum ausente; so historico (DEL_/_DEL) fica no botao Tabelas ausentes
            if (_absent.Any(a => !a.IsHistory)) ShowCreates();
        }
        catch (OperationCanceledException)
        {
            _rows = new();
            _grid.ItemsSource = null;
            UpdateCards();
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
        UpdateCards();
        UpdateFilterButton();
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
