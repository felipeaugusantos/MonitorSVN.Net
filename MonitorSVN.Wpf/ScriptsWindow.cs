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

    private sealed class FolderItem : System.ComponentModel.INotifyPropertyChanged
    {
        private bool _checked;
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        /// <summary>Chamado quando o usuario marca ou desmarca (atualiza contador e etapas).</summary>
        public Action? Changed { get; set; }
        /// <summary>Banco que o automatico escolheu na ultima varredura.</summary>
        public string Resolved { get; set; } = "";
        public string Tip => Database.Length > 0 ? $"Banco desta versão: {Database}"
            : Resolved.Length > 0 ? $"Automático: na última varredura usou {Resolved}"
            : "Automático = banco sugerido pelo nome da versão (se existir no servidor) ou o banco padrão. Escolha um banco para fixar.";
        public string Name { get; init; } = "";
        public bool Checked { get => _checked; set { if (_checked == value) return; _checked = value; Changed?.Invoke(); } }
        /// <summary>Banco escolhido para esta versao; vazio = automatico (sugerido pelo nome ou o banco padrao).</summary>
        public string Database { get; set; } = "";
        public string DatabaseChoice
        {
            get => Database.Length == 0 ? AutoDb : Database;
            set { Database = value is null || value == AutoDb ? "" : value; PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Tip))); }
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
    private readonly ComboBox _divFilter = new() { Width = 250, Height = 28, Margin = new Thickness(8, 0, 0, 0), ToolTip = "Filtra os scripts que têm divergência de um tipo (tipo, tamanho, sinal, NULL/DEFAULT, chave...)." };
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
    private readonly Button _open = new() { Content = "Abrir script", Height = 28, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false,
        ToolTip = "Abre o script selecionado no programa padrão (também com duplo clique na linha)." };
    private readonly Button _copy = new() { Content = "Copiar comandos", Height = 28, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false,
        ToolTip = "Copia para a área de transferência só os comandos que faltam do script selecionado, para colar direto no Workbench." };
    private readonly Button _absentBtn = new() { Content = "Tabelas ausentes", Height = 28, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false,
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
    private readonly Button _cfgToggle = new() { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Height = 28, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 0, 6) };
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

    private readonly ComboBox _filter = new() { Width = 230, Height = 28, ToolTip = "Filtra a tabela e o CSV por situação. O .sql único não usa o filtro: sempre leva tudo que falta." };
    private readonly TextBox _find = new() { Width = 320, Height = 28, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Procura no nome do script (ex.: 2856), na versão e no resumo dos comandos. Operadores: tabela:PEDIDO · situação:divergente · banco:AUTCOM · versão:48.2 · texto:DROP (Enter lê o conteúdo dos .sql)." };
    private readonly TextBlock _findHint = new() { Text = "Script, versão ou comando", IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    private readonly TextBlock _shown = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly ProgressBar _progress = new() { Height = 6, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Button _cancel = new() { Content = "Cancelar", Width = 90, Height = 34, MinHeight = 0, Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
    private readonly MenuItem _csvCmd = new() { Header = "CSV por comando", IsEnabled = false,
        ToolTip = "Uma linha por comando, com o tipo que o script pede e o que o banco tem. Serve para investigar divergências em planilha." };
    private System.ComponentModel.ICollectionView? _view;
    private readonly MenuItem _csv = new() { Header = "CSV dos scripts (o que está na tabela)", IsEnabled = false };
    private readonly Button _sql = new() { Content = "Gerar .sql único", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
    private List<ScriptRow> _rows = new();
    private CancellationTokenSource? _cts;
    private readonly Button _export = new() { Content = "Mais ▾", Height = 34, MinHeight = 0, MinWidth = 96, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0),
        ToolTip = "Gerar .sql único (Ctrl+G), rodar em ordem, marcar como rodados, CSV, o que entra no .sql e as tabelas ausentes." };
    private readonly Button _filtersBtn = new() { Height = 28, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 12, 0),
        ToolTip = "Filtrar por situação, tipo de divergência ou só os comandos destrutivos." };
    private readonly Button _clearFilters = new() { Content = "Limpar filtros", Height = 28, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 12, 0), MinHeight = 0 };
    private readonly StackPanel _filterRow = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
    private readonly Button _optToggle = new() { HorizontalAlignment = HorizontalAlignment.Left, Height = 28, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 10, 0, 0) };
    private readonly StackPanel _optPanel = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 4, 0, 0) };
    private readonly TextBlock _selName = new() { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 12, 0) };
    private readonly StackPanel _cards = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed };
    private readonly Dictionary<string, (Border Box, TextBlock Count)> _cardMap = new();

    // memoria so da sessao (nada disso vai para as configuracoes)
    private static double s_w, s_h;
    private static int s_detailTab;
    private static bool s_detailOpen = true;
    private readonly RowDefinition _detailRow = new() { Height = new GridLength(1, GridUnitType.Star), MinHeight = 130 };
    private readonly Button _detailToggle = new() { Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 0, 0),
        ToolTip = "Esconde ou mostra o painel de comandos, conferência e script completo (Ctrl+D)" };
    private GridSplitter? _splitter;
    private static int s_groupMode;
    private static readonly HashSet<string> s_hiddenCols = new();

    private readonly List<FolderItem> _allFolders = new();
    private HashSet<string> _knownFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly TextBox _vFind = new() { Width = 170, Height = 28, VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "Filtra a lista de versões pelo nome. Marcar todas, Só as novas e Inverter valem para o que está visível." };
    private readonly TextBlock _vCount = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
    private readonly List<(Border Box, TextBlock Text)> _stepBoxes = new();
    private readonly Button _next = new() { Height = 34, Padding = new Thickness(16, 0, 16, 0), MinWidth = 160 };
    private NextAction _nextAction = NextAction.Scan;
    private bool _scanned;
    private readonly Border _banner = new() { Visibility = Visibility.Collapsed, Padding = new Thickness(12, 6, 8, 6), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
    private readonly TextBlock _bannerText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _bannerActions = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly TabControl _detailTabs = new();
    private readonly StackPanel _cmdList = new();
    private readonly TextBox _full = new() { IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 13,
        Height = double.NaN, VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch, Padding = new Thickness(8, 6, 8, 6) };
    private readonly ComboBox _groupCombo = new() { Width = 170, Height = 28, Margin = new Thickness(6, 0, 0, 0),
        ToolTip = "Agrupa a tabela com cabeçalhos que recolhem: por versão, situação, banco ou tabela principal." };
    private readonly Button _colsBtn = new() { Content = "Colunas ▾", Height = 28, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0), ToolTip = "Mostra ou esconde colunas da tabela (vale até fechar o app)." };
    private readonly Button _wizard = new() { Content = "Rodar em ordem…", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false,
        ToolTip = "Assistente: mostra um script por vez, na ordem certa, para copiar e rodar no Workbench. O app não roda nada no banco." };
    private readonly Button _setSave = new() { Content = "Salvar seleção como…", Height = 28, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Guarda as versões marcadas (e o banco de cada uma) com um nome. Sem senhas." };
    private readonly Button _setMenu = new() { Content = "Conjuntos ▾", Height = 28, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Aplica ou exclui um conjunto de versões salvo." };
    private readonly TextBlock _emptyMsg = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center, MaxWidth = 520, FontSize = 14, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private Dictionary<string, string>? _prevSnap;
    private DateTime _prevAt;
    private string _prevKey = "";
    private string _deltaText = "";
    private Dictionary<string, List<ScriptDependency>> _deps = new();
    private ScriptSearchSpec _spec = ScriptsPlan.ParseSearch("");
    private readonly Dictionary<string, string> _texts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Button _markSel = new() { Content = "Marcar selecionados como rodados", IsEnabled = false,
        ToolTip = "Marca só os scripts selecionados na tabela como já rodados. É um registro do app: nada é executado no banco." };
    private readonly Button _helpBtn = new() { Content = "?", Width = 34, Height = 34, Margin = new Thickness(8, 0, 0, 0), ToolTip = "Atalhos e ajuda (F1)" };
    private readonly TextBlock _elapsed = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Visibility = Visibility.Collapsed };
    private System.Windows.Threading.DispatcherTimer? _tick;
    private readonly System.Diagnostics.Stopwatch _watch = new();
    private System.Windows.Threading.DispatcherTimer? _undoTimer;
    private List<(string Db, ScriptRow Row)> _undo = new();
    private List<ScriptRow> _undoExported = new();
    private TextBlock? _cardSub;

    public ScriptsWindow(Window owner, AppSettings settings, Action save, ScriptsRunStore runStore)
    {
        _runStore = runStore;
        _settings = settings;
        _save = save;
        _knownFolders = new HashSet<string>(settings.ScriptsFolders, StringComparer.OrdinalIgnoreCase);
        // nao passa da tela (notebook de 768 px) e fecha com Esc; janela independente, por isso aparece na barra de tarefas
        UiKit.StyleTool(this, "Scripts a rodar", 1000, 800, 820, 620);
        if (s_w > 0 && s_h > 0)
        {
            var wa = SystemParameters.WorkArea;
            Width = Math.Max(MinWidth, Math.Min(s_w, wa.Width - 40));
            Height = Math.Max(MinHeight, Math.Min(s_h, wa.Height - 40));
        }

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
        pillText.SetValue(TextBlock.FontSizeProperty, 12.5);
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
        var warnStyle = new Style(typeof(TextBlock));
        warnStyle.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("DangerBrush")));
        warnStyle.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.Bold));
        warnStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, "Ainda tem comando destrutivo (DROP, DELETE, TRUNCATE ou UPDATE sem WHERE)"));
        _grid.Columns.Insert(1, new DataGridTextColumn { Header = "⚠", Binding = new System.Windows.Data.Binding(nameof(ScriptRow.DangerMark)), Width = 38, ElementStyle = warnStyle, SortMemberPath = nameof(ScriptRow.DangerMark) });
        _grid.Columns.Insert(4, new DataGridTextColumn { Header = "Banco", Binding = new System.Windows.Data.Binding(nameof(ScriptRow.Database)), Width = 190, SortMemberPath = nameof(ScriptRow.Database) });
        _grid.Columns.Insert(5, new DataGridTextColumn { Header = "A rodar", Binding = new System.Windows.Data.Binding(nameof(ScriptRow.PendingCommands)), Width = 74, SortMemberPath = nameof(ScriptRow.PendingCommands) });
        _grid.Columns.Insert(2, new DataGridTextColumn { Header = "Ordem", Binding = new System.Windows.Data.Binding(nameof(ScriptRow.OrderMark)), Width = 86, SortMemberPath = nameof(ScriptRow.OrderMark),
            HeaderStyle = null });
        ApplyColumns();
        _grid.SelectionMode = DataGridSelectionMode.Extended;
        _grid.SelectionUnit = DataGridSelectionUnit.FullRow;
        _grid.GridLinesVisibility = DataGridGridLinesVisibility.None;   // sem linhas entre os scripts
        _grid.GroupStyle.Add(BuildGroupStyle(s_groupMode));
        _groupCombo.ItemsSource = new[] { "Sem grupo", "Por versão", "Por situação", "Por banco", "Por tabela principal" };
        _groupCombo.SelectedIndex = Math.Clamp(s_groupMode, 0, 4);
        _groupCombo.SelectionChanged += (_, _) => { s_groupMode = Math.Max(0, _groupCombo.SelectedIndex); ApplyGrouping(); };
        _colsBtn.Click += (_, _) => ShowColumnsMenu();
        _wizard.Click += (_, _) => RunWizard();
        _setSave.Click += (_, _) => SaveSet();
        _setMenu.Click += (_, _) => ShowSetsMenu();
        _find.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;   // Enter na busca nao dispara o Varrer (botao padrao)
            if (_spec.NeedsText) _ = LoadTextsAsync();
        };
        _vFind.TextChanged += (_, _) => _folders.Items.Refresh();
        _folders.Items.Filter = o => o is FolderItem f && ScriptsView.VersionMatches(f.Name, _vFind.Text);
        _markSel.Click += (_, _) => MarkRows(Selected());
        _helpBtn.Click += (_, _) => ShowHelp();
        _next.Click += async (_, _) => await RunNextAsync();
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
        // as acoes do lote moram no menu; os botoes seguem (fora da tela) guardando o estado habilitado e o motivo
        var batch = new (Button Source, string Header, Action Do)[]
        {
            (_sql, "Gerar .sql único", ExportSql), (_wizard, "Rodar em ordem…", RunWizard), (_markRun, "Marcar como rodados", MarkRun)
        };
        var batchItems = new List<(MenuItem Item, Button Source)>();
        foreach (var (source, header, act) in batch)
        {
            var item = new MenuItem { Header = header };
            if (ReferenceEquals(source, _sql)) item.InputGestureText = "Ctrl+G";
            ToolTipService.SetShowOnDisabled(item, true);
            item.Click += (_, _) => act();
            batchItems.Add((item, source));
            exportMenu.Items.Add(item);
        }
        exportMenu.Items.Add(new Separator());
        exportMenu.Items.Add(_csv);
        exportMenu.Items.Add(_csvCmd);
        exportMenu.Items.Add(new Separator());
        exportMenu.Items.Add(_incUnverif);
        exportMenu.Items.Add(_incSuggest);
        exportMenu.Items.Add(new Separator());
        var absentItem = new MenuItem { Header = "Tabelas ausentes…", IsEnabled = false };
        absentItem.Click += (_, _) => ShowAbsent();
        _absentBtn.IsEnabledChanged += (_, _) => absentItem.IsEnabled = _absentBtn.IsEnabled;
        exportMenu.Items.Add(absentItem);
        _export.Click += (_, _) => { exportMenu.PlacementTarget = _export; exportMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top; exportMenu.IsOpen = true; };
        _sql.Content = "Gerar .sql único";   // secundario: o botao principal da janela e o do passo (Próximo passo)

        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(_scan);
        left.Children.Add(_helpBtn);
        _scan.ToolTip = "Varre as versões marcadas (F5)";
        var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        // lote: o que fazer com o resultado da varredura; o principal (Gerar .sql) por ultimo, antes de Fechar
        right.Children.Add(_export);
        right.Children.Add(close);
        var buttons = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(right, 1);
        buttons.Children.Add(left);
        buttons.Children.Add(right);
        ExplainDisabled(_sql, "faça uma varredura primeiro");
        ExplainDisabled(_markRun, "faça uma varredura com scripts a rodar");
        ExplainDisabled(_wizard, "faça uma varredura com scripts a rodar");
        ExplainDisabled(_open, "selecione um script na tabela");
        ExplainDisabled(_copy, "selecione um script que ainda tenha comando a rodar");
        ExplainDisabled(_unmark, "selecione um script já marcado como rodado");
        ExplainDisabled(_markSel, "selecione, na tabela, scripts conferidos com um banco");
        foreach (var (item, source) in batchItems) Mirror(item, source);
        // ferramentas em 28 px: o estilo global tem altura minima de 32
        foreach (var b in new[] { _filtersBtn, _colsBtn, _setSave, _setMenu, _optToggle, _cfgToggle, all, none }) b.MinHeight = 0;

        // acoes do script selecionado ficam junto do detalhe
        foreach (var b in new[] { _open, _copy, _unmark, _markSel }) { b.Height = 28; b.MinHeight = 0; b.Padding = new Thickness(12, 0, 12, 0); b.Margin = new Thickness(0, 0, 8, 0); }
        _unmark.Content = "Desmarcar como rodado";
        _selName.Text = "Script selecionado: nenhum";
        _selName.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var detailBar = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        detailBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        detailBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var detailBtns = new StackPanel { Orientation = Orientation.Horizontal };
        detailBtns.Children.Add(_open);
        detailBtns.Children.Add(_copy);
        var rowMenu = new ContextMenu();
        foreach (var (source, header, act) in new (Button, string, Action)[] { (_unmark, "Desmarcar como rodado", Unmark), (_markSel, "Marcar selecionados como rodados", () => MarkRows(Selected())) })
        {
            var item = new MenuItem { Header = header };
            ToolTipService.SetShowOnDisabled(item, true);
            item.Click += (_, _) => act();
            Mirror(item, source);
            rowMenu.Items.Add(item);
        }
        var rowMore = new Button { Content = "Mais ▾", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 0), ToolTip = "Marcar ou desmarcar os scripts selecionados como rodados." };
        rowMore.Click += (_, _) => { rowMenu.PlacementTarget = rowMore; rowMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; rowMenu.IsOpen = true; };
        System.Windows.Automation.AutomationProperties.SetName(rowMore, "Mais ações do script selecionado");
        detailBtns.Children.Add(rowMore);
        detailBtns.Children.Add(_detailToggle);
        _detailToggle.Click += (_, _) => { s_detailOpen = !s_detailOpen; ApplyDetailOpen(); };
        System.Windows.Automation.AutomationProperties.SetName(_detailToggle, "Mostrar ou esconder o detalhe do script");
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
        var rootLbl = Lbl("Pasta das versões");
        rootLbl.ToolTip = "Cada subpasta é uma versão.";
        pageVersions.Children.Add(rootLbl);
        pageVersions.Children.Add(rootRow);
        var versionsLbl = Lbl("Versões a varrer", 10);
        versionsLbl.ToolTip = "O combo de cada versão escolhe o banco; “automático” usa o sugerido pelo nome.";
        pageVersions.Children.Add(versionsLbl);
        var onlyNew = new Button { Content = "Só as novas", Height = 28, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "Marca só as versões que ainda não foram marcadas numa varredura anterior (e desmarca as outras)." };
        var invert = new Button { Content = "Inverter", Height = 28, Padding = new Thickness(10, 0, 10, 0), ToolTip = "Marca o que está desmarcado e desmarca o que está marcado (só as versões visíveis)." };
        onlyNew.Click += (_, _) => { foreach (var f in VisibleFolders()) f.Checked = !_knownFolders.Contains(f.Name); _folders.Items.Refresh(); };
        onlyNew.MinHeight = invert.MinHeight = 0;
        invert.Click += (_, _) => { foreach (var f in VisibleFolders()) f.Checked = !f.Checked; _folders.Items.Refresh(); };
        var vBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        var vLbl = new TextBlock { Text = "Filtrar", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        vLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _vCount.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        vBar.Children.Add(vLbl); vBar.Children.Add(_vFind); vBar.Children.Add(_vCount); vBar.Children.Add(onlyNew); vBar.Children.Add(invert); vBar.Children.Add(_setSave); vBar.Children.Add(_setMenu);
        System.Windows.Automation.AutomationProperties.SetName(onlyNew, "Marcar só as versões novas");
        System.Windows.Automation.AutomationProperties.SetName(invert, "Inverter a marcação das versões");
        pageVersions.Children.Add(vBar);
        pageVersions.Children.Add(_folders);
        pageVersions.Children.Add(marks);

        // ---- MySQL (banco modelo)
        _db.Width = double.NaN;
        var pageMySql = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        pageMySql.Children.Add(PageHeader("Compara os ADD de coluna com o banco modelo. Opcional; só lê a estrutura.", _mysqlBadge));
        pageMySql.Children.Add(Row((Field("Servidor", _host), 3), (Field("Porta", _port), 1)));
        pageMySql.Children.Add(Row((Field("Usuário", _user), 1), (Field("Senha", UiKit.PasswordField(_pass, "MySQL")), 1)));
        pageMySql.Children.Add(Row((Field("Banco padrão", _db, "Usado nas versões sem banco próprio e sem sugestão."), 3), (Field(null, _connect), 0)));

        // ---- Diario
        _dVersion.Width = double.NaN;
        var pageDiario = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        pageDiario.Children.Add(PageHeader("Campos novos dos requisitos que faltam no banco modelo. Opcional; só leitura.", _diarioBadge));
        pageDiario.Children.Add(Row((Field("Servidor", _dHost), 3), (Field("Porta", _dPort), 1)));
        pageDiario.Children.Add(Row((Field("Banco", _dDb), 1), (Field("Usuário", _dUser), 1)));
        pageDiario.Children.Add(Row((Field("Senha", UiKit.PasswordField(_dPass, "Diário")), 1), (Field("Versão do DDL", _dVersion), 1), (Field(null, _dLoad), 0)));
        pageDiario.Children.Add(Row((Field("Requisito (opcional)", _dReq), 1), (Field(null, _dCheck), 0)));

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
        root.RowDefinitions.Add(_detailRow);                                                                              // 6 detalhe
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                          // 7 progresso e status
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                          // 8 botoes

        // a configuracao rola quando a janela e baixa e recolhe depois da varredura, para a tabela ficar com o espaco
        _topScroll = new ScrollViewer { Content = top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 8, 0) };
        // reserva o espaco fixo (filtro, divisor, status, botoes) + minimos da tabela e do detalhe; o resto e da configuracao
        SizeChanged += (_, _) => UpdateTopMax();
        _cfgToggle.Content = _cfgText;
        _cfgToggle.Click += (_, _) => SetConfigVisible(_topScroll.Visibility != Visibility.Visible);
        var config = new StackPanel();
        config.Children.Add(_cfgToggle);
        config.Children.Add(_topScroll);

        _findHint.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _find.TextChanged += (_, _) => _findHint.Visibility = _find.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var findBox = new Grid();
        findBox.Children.Add(_find);
        findBox.Children.Add(_findHint);
        _shown.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var filterBar = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) };
        filterBar.Children.Add(_filtersBtn);
        filterBar.Children.Add(_clearFilters);
        filterBar.Children.Add(findBox);
        filterBar.Children.Add(_shown);
        var groupLbl = new TextBlock { Text = "Agrupar", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        groupLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        filterBar.Children.Add(groupLbl);
        filterBar.Children.Add(_groupCombo);
        filterBar.Children.Add(_colsBtn);
        var showLbl = new TextBlock { Text = "Situação", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        showLbl.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _filterRow.Children.Add(showLbl);
        _filterRow.Children.Add(_filter);
        _filterRow.Children.Add(_divFilter);
        _filterRow.Children.Add(_dangerOnly);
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
        filterArea.Children.Add(_banner);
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
        _splitter = splitter;

        _status.Margin = new Thickness(0);
        _status.VerticalAlignment = VerticalAlignment.Center;
        _cancel.Margin = new Thickness(12, 0, 0, 0);
        DockPanel.SetDock(_cancel, Dock.Right);
        var statusRow = new DockPanel { LastChildFill = true };
        statusRow.Children.Add(_cancel);
        statusRow.Children.Add(_elapsed);
        statusRow.Children.Add(_status);
        _progress.Margin = new Thickness(0, 0, 0, 6);
        var statusInner = new StackPanel();
        statusInner.Children.Add(_progress);
        statusInner.Children.Add(statusRow);
        var statusPanel = new Border { Child = statusInner, Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 10, 0, 0), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
        statusPanel.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
        statusPanel.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_status, System.Windows.Automation.AutomationLiveSetting.Polite);

        _next.SetResourceReference(StyleProperty, "PrimaryButton");
        var stepsPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        for (var i = 0; i < ScriptsView.Steps.Length; i++)
        {
            var st = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold };
            var sb = new Border { Child = st, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(0, 0, 6, 0), BorderThickness = new Thickness(1) };
            _stepBoxes.Add((sb, st));
            stepsPanel.Children.Add(sb);
        }
        var stepsBar = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        stepsBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        stepsBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_next, 1);
        stepsBar.Children.Add(stepsPanel);
        stepsBar.Children.Add(_next);
        var head = new StackPanel();
        head.Children.Add(stepsBar);
        head.Children.Add(config);
        _bannerText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var bannerDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_bannerActions, Dock.Right);
        bannerDock.Children.Add(_bannerActions);
        bannerDock.Children.Add(_bannerText);
        _banner.Child = bannerDock;
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_banner, System.Windows.Automation.AutomationLiveSetting.Polite);

        var cmdScroll = new ScrollViewer { Content = _cmdList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 8, 8, 0) };
        _detailTabs.SetResourceReference(StyleProperty, "PageTabs");
        _detailTabs.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "PageTab");
        _detailTabs.Items.Add(new TabItem { Header = "Comandos a rodar", Content = cmdScroll });
        _detailTabs.Items.Add(new TabItem { Header = "Conferência", Content = _detail });
        _detailTabs.Items.Add(new TabItem { Header = "Script completo", Content = _full });
        _detailTabs.SelectedIndex = Math.Clamp(s_detailTab, 0, 2);
        _detailTabs.SelectionChanged += (s, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, _detailTabs)) return;
            s_detailTab = _detailTabs.SelectedIndex;
            if (s_detailTab == 2) LoadFull(_grid.SelectedItem as ScriptRow);
        };
        _full.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        _full.SetResourceReference(ForegroundProperty, "TextBrush");
        _elapsed.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        DockPanel.SetDock(_elapsed, Dock.Right);

        Grid.SetRow(head, 0);
        Grid.SetRow(filterArea, 1);
        Grid.SetRow(_grid, 3);
        _grid.Margin = new Thickness(0);
        Grid.SetRow(splitter, 4);
        Grid.SetRow(detailBar, 5);
        Grid.SetRow(_detailTabs, 6);
        Grid.SetRow(statusPanel, 7);
        Grid.SetRow(buttons, 8);
        root.Children.Add(head);
        root.Children.Add(filterArea);
        root.Children.Add(_grid);
        Grid.SetRow(_emptyMsg, 3);
        _emptyMsg.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        root.Children.Add(_emptyMsg);
        root.Children.Add(splitter);
        root.Children.Add(detailBar);
        root.Children.Add(_detailTabs);
        root.Children.Add(statusPanel);
        root.Children.Add(buttons);
        Content = root;

        SetConfigVisible(true);
        ApplyDetailOpen();
        UpdateEmpty();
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
            else if (e.Key == Key.F5) { e.Handled = true; if (_scan.IsEnabled) _ = ScanAsync(); }
            else if (e.Key == Key.D && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; s_detailOpen = !s_detailOpen; ApplyDetailOpen(); }
            else if (e.Key == Key.G && Keyboard.Modifiers == ModifierKeys.Control) { e.Handled = true; if (_sql.IsEnabled) ExportSql(); }
            else if (e.Key == Key.C && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) { e.Handled = true; if (_copy.IsEnabled) CopyCommands(); }
            else if (e.Key == Key.F1) { e.Handled = true; ShowHelp(); }
        };
        foreach (var (el, name) in new (DependencyObject, string)[]
        {
            (_root, "Pasta das versões"), (_sub, "Subpasta dos scripts em cada versão"), (_folders, "Versões a varrer"),
            (_host, "Servidor MySQL"), (_port, "Porta do MySQL"), (_user, "Usuário do MySQL"), (_db, "Banco padrão"), (_connect, "Conectar ao MySQL"),
            (_dHost, "Servidor do Diário"), (_dPort, "Porta do Diário"), (_dDb, "Banco do Diário"), (_dUser, "Usuário do Diário"),
            (_dVersion, "Versão do DDL"), (_dReq, "Requisito"), (_dLoad, "Carregar versões do Diário"), (_dCheck, "Conferir requisitos do Diário"),
            (_find, "Buscar scripts"), (_filter, "Filtrar por situação"), (_divFilter, "Filtrar por tipo de divergência"), (_grid, "Scripts encontrados"),
            (_detail, "Detalhe do script selecionado"), (_scan, "Varrer"), (_cancel, "Cancelar a varredura"), (_sql, "Gerar .sql único"),
            (_markRun, "Marcar como rodados"), (_export, "Mais ações da varredura"), (_open, "Abrir script"), (_copy, "Copiar comandos"),
            (_unmark, "Desmarcar como rodado"), (_absentBtn, "Tabelas ausentes"), (_filtersBtn, "Filtros"), (_clearFilters, "Limpar filtros"),
        })
            System.Windows.Automation.AutomationProperties.SetName(el, name);
        foreach (var (el, name) in new (DependencyObject, string)[]
        {
            (_vFind, "Filtrar versões"), (_next, "Próximo passo"), (_groupCombo, "Agrupar a tabela por"), (_colsBtn, "Colunas da tabela"), (_wizard, "Rodar em ordem"), (_setSave, "Salvar seleção de versões"), (_setMenu, "Conjuntos de versões"), (_markSel, "Marcar selecionados como rodados"),
            (_helpBtn, "Atalhos e ajuda"), (_detailTabs, "Detalhe do script"), (_full, "Conteúdo completo do script"), (_cmdList, "Comandos a rodar do script"),
            (_banner, "Aviso"), (_elapsed, "Tempo da varredura"),
        })
            System.Windows.Automation.AutomationProperties.SetName(el, name);
        Loaded += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_root.Text)) LoadFolders();
            SetStatus(SelectedDatabase is { } saved
                ? $"Banco modelo: {saved} (salvo). Marque as versões e clique em Varrer; use Conectar só para trocar de banco."
                : "Informe a pasta das versões, marque as que entram e clique em Varrer.");
        };
        Closed += (_, _) =>
        {
            _cts?.Cancel(); StopTicker(); _undoTimer?.Stop();
            if (WindowState == WindowState.Normal) { s_w = ActualWidth; s_h = ActualHeight; }
            Persist();
        };
        _db.SelectionChanged += (_, _) => UpdateSteps();
        _incUnverif.Click += (_, _) => { UpdateCards(); UpdateRowButtons(); ShowDetail(); };
        UpdateVersionCounter();
        UpdateSteps();
        ShowDetail();
    }


    // ---------------------------------------------------------------- blocos de tela (campos com rotulo, selos, senha)

    private static Border NewBadge()
    {
        var t = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold };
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
    private static StackPanel Field(string? label, FrameworkElement control, string? hint = null)
    {
        control.Width = double.NaN;
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        var sp = new StackPanel();
        if (label is null)
            sp.VerticalAlignment = VerticalAlignment.Bottom;   // botao ao lado de um campo: alinha pela base, sem rotulo vazio
        else
        {
            var l = new TextBlock { Text = label, FontSize = 12.5, Margin = new Thickness(0, 8, 0, 4) };
            l.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            sp.Children.Add(l);
        }
        sp.Children.Add(control);
        if (hint is not null)
        {
            var h = new TextBlock { Text = hint, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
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

    /// <summary>Item de menu que acompanha o habilitado e o tooltip (motivo) do botao guardado fora da tela.</summary>
    private static void Mirror(MenuItem item, Button source)
    {
        void Apply() { item.IsEnabled = source.IsEnabled; item.ToolTip = source.ToolTip; }
        source.IsEnabledChanged += (_, _) => Apply();
        Apply();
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
        void Add(string? status, string label, string brush, bool primary = false)
        {
            var count = new TextBlock { FontSize = primary ? 24 : 18, FontWeight = FontWeights.SemiBold, Text = "0" };
            count.SetResourceReference(TextBlock.ForegroundProperty, brush);
            var text = new TextBlock { Text = label, FontSize = 12.5 };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            var inner = new StackPanel();
            inner.Children.Add(count);
            inner.Children.Add(text);
            if (primary)
            {
                _cardSub = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 0) };
                _cardSub.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
                inner.Children.Add(_cardSub);
            }
            var box = new Border { Child = inner, Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 8, 0), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Cursor = Cursors.Hand,
                ToolTip = status is null ? "Mostrar todos os scripts" : $"Mostrar só: {label}" };
            box.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            box.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
            box.Focusable = true;
            KeyboardNavigation.SetIsTabStop(box, true);
            box.MouseLeftButtonUp += (_, _) => PickStatus(status);
            box.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { e.Handled = true; PickStatus(status); } };
            _cardMap[status ?? ""] = (box, count);
            _cards.Children.Add(box);
        }
        Add(null, "Todos", "TextBrush");
        Add("Rodar", "A rodar", "WarningBrush", primary: true);
        Add("Tabela ausente", "Tabela ausente", "DangerBrush");
        Add("Divergente", "Divergentes", "DangerBrush");
        Add("Não verificável", "Não verificáveis", "WarningBrush");
        Add("Já aplicado", "Já aplicados", "SuccessBrush");
        Add("Já rodado", "Já rodados", "SuccessBrush");
        Add(DangerKey, "Destrutivos", "DangerBrush");
    }

    private const string DangerKey = "!destrutivo";

    /// <summary>Esconde ou mostra o painel de detalhe; escondido, a tabela fica com o espaco.</summary>
    private void ApplyDetailOpen()
    {
        var open = s_detailOpen;
        _detailTabs.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (_splitter is not null) _splitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _detailRow.MinHeight = open ? 130 : 0;
        _detailRow.Height = open ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        _detailToggle.Content = open ? "▾ Esconder detalhe" : "▸ Mostrar detalhe";
        UpdateTopMax();
    }

    /// <summary>A configuracao rola quando a janela e baixa: reserva o espaco fixo (filtro, status, botoes) e os minimos da tabela e do detalhe.</summary>
    private void UpdateTopMax() => _topScroll.MaxHeight = Math.Max(120, ActualHeight - 40 - 36 - (s_detailOpen ? 540 : 400));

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
        UpdateEmpty();
        _cards.Visibility = _rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (key, (box, count)) in _cardMap)
        {
            var n = key.Length == 0 ? _rows.Count : key == DangerKey ? _rows.Count(r => r.HasDanger) : _rows.Count(r => r.Status == key);
            count.Text = n.ToString("N0");
            var on = key.Length == 0 ? SelectedStatus is null : key == DangerKey ? _dangerOnly.IsChecked == true : SelectedStatus == key;
            System.Windows.Automation.AutomationProperties.SetName(box, $"Filtro {(key.Length == 0 ? "Todos" : ((TextBlock)((StackPanel)box.Child).Children[1]).Text.TrimStart('✓', ' '))}: {n}{(on ? " (ativo)" : "")}");
            box.SetResourceReference(Border.BorderBrushProperty, on ? "PrimaryBrush" : "BorderBrush");
            box.BorderThickness = new Thickness(on ? 2 : 1);
            box.Opacity = n == 0 && key.Length > 0 ? 0.5 : 1;
            var label = (TextBlock)((StackPanel)box.Child).Children[1];
            label.Text = (on ? "✓ " : "") + label.Text.TrimStart('✓', ' ');
            var bg = on || n > 0 && key == "Rodar" ? "PrimarySoftBrush"
                : n > 0 && (key == "Divergente" || key == "Tabela ausente" || key == DangerKey) ? "DangerSoftBrush" : "SurfaceBrush";
            box.SetResourceReference(Border.BackgroundProperty, bg);
        }
        if (_cardSub is not null)
        {
            var include = _incUnverif.IsChecked == true;
            var rodar = _rows.Where(r => r.Status == "Rodar").ToList();
            _cardSub.Text = ScriptsView.CardSummary(rodar.Count, rodar.Sum(r => r.Check?.Commands.Count(c => c.PendingMissing) ?? 0));
        }
        UpdateSteps();
    }

    private void UpdateFilterButton()
    {
        var active = (SelectedStatus is not null ? 1 : 0) + (SelectedDivergence is not null ? 1 : 0) + (_dangerOnly.IsChecked == true ? 1 : 0);
        var open = _filterRow.Visibility == Visibility.Visible;
        _filtersBtn.Content = $"Filtros{(active > 0 ? $" · {active} {(active == 1 ? "ativo" : "ativos")}" : "")} {(open ? "▴" : "▾")}";
        _clearFilters.Visibility = active > 0 ? Visibility.Visible : Visibility.Collapsed;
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
        combo.SetValue(FrameworkElement.HeightProperty, 26.0);
        combo.SetValue(Control.FontSizeProperty, 12.5);
        combo.SetValue(FrameworkElement.MarginProperty, new Thickness(20, 2, 0, 0));
        combo.SetBinding(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding(nameof(FolderItem.Tip)));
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

    private List<ScriptRow> Selected() => _grid.SelectedItems.OfType<ScriptRow>().ToList();

    private void UpdateRowButtons()
    {
        var sel = Selected();
        var row = sel.Count == 1 ? sel[0] : null;
        var include = _incUnverif.IsChecked == true;
        _selName.Text = sel.Count == 0 ? "Script selecionado: nenhum" : sel.Count == 1 ? "Script selecionado: " + sel[0].Name : $"{sel.Count:N0} scripts selecionados";
        _unmark.IsEnabled = row is { RunMark: not null };
        _open.IsEnabled = row is not null;
        _copy.IsEnabled = sel.Any(r => r.NeedsRun(include));
        _markSel.IsEnabled = sel.Any(r => r.Database is not null && r.RunMark is null && !r.Duplicate);
    }

    private void OpenScript()
    {
        if (_grid.SelectedItems.Count != 1 || _grid.SelectedItem is not ScriptRow row) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(row.Path) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            SetStatus($"Não foi possível abrir {row.Name}: {ex.Message}");
        }
    }

    private static string DecodeSql(byte[] bytes)
    {
        try { return new System.Text.UTF8Encoding(false, true).GetString(bytes); }
        catch (System.Text.DecoderFallbackException) { return System.Text.Encoding.Latin1.GetString(bytes); }
    }

    private void CopyCommands()
    {
        var rows = Selected();
        if (rows.Count == 0) return;
        var include = _incUnverif.IsChecked == true;
        try
        {
            string text;
            if (rows.Count == 1 && rows[0].Check is null) text = rows[0].ReadText();
            else
            {
                var bytes = ScriptScanner.Combine(rows.Where(r => r.Check is not null).ToList(), new List<string>(), include, null, false);
                text = rows.Count == 1 ? rows[0].TextEncoding.GetString(bytes) : DecodeSql(bytes);
            }
            var who = rows.Count == 1 ? rows[0].Name : $"{rows.Count:N0} scripts";
            if (string.IsNullOrWhiteSpace(text)) { SetStatus($"{who}: nada a copiar (nenhum comando falta)."); return; }
            Clipboard.SetText(text);
            var n = rows.Where(r => !r.Duplicate && r.RunMark is null && r.Check is not null).Sum(r => ScriptsView.ToRun(r.Check!, include).Count);
            SetStatus($"{who}: comandos copiados para a área de transferência ({n:N0} comando(s)).");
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
        _detailTabs.SelectedIndex = 1;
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

    private TextBlock Muted(string text)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 8) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        return t;
    }

    private void ShowDetail()
    {
        var row = _grid.SelectedItem as ScriptRow;
        _cmdList.Children.Clear();
        _full.Text = "";
        if (row is { Check: { } check })
        {
            _detail.Text = ScriptsView.ConferenceText(check);
            FillCommands(check);
            var depText = ScriptsPlan.DependencyText(ScriptsPlan.DependenciesOf(_deps, row));
            if (depText.Length > 0)
            {
                var d = Muted("⛓ " + depText + ". Sem isso, estes comandos dão erro por faltar a tabela.");
                d.FontWeight = FontWeights.SemiBold;
                d.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
                _cmdList.Children.Insert(0, d);
                _detail.Text = depText + "\r\n\r\n" + _detail.Text;
            }
            if (_spec.Texts.Count > 0 && _texts.TryGetValue(row.Path, out var found))
                foreach (var term in _spec.Texts)
                    if (ScriptsPlan.Snippet(found, term) is { Length: > 0 } sn) _cmdList.Children.Insert(0, Muted($"Achado no texto ({term}): {sn}"));
        }
        else
        {
            var dup = row is { Duplicate: true };
            _detail.Text = dup ? "Duplicado: já aparece antes, com o mesmo nome e tamanho." : "";
            _cmdList.Children.Add(Muted(row is null ? "Selecione um script na tabela para ver os comandos a rodar."
                : dup ? "Duplicado: já aparece antes, com o mesmo nome e tamanho."
                : "Este script não foi comparado com o banco: veja a aba Script completo."));
        }
        if (_detailTabs.SelectedIndex == 2) LoadFull(row);
    }

    private void FillCommands(ScriptCheck check)
    {
        var cmds = ScriptsView.ToRun(check, _incUnverif.IsChecked == true);
        if (cmds.Count == 0) { _cmdList.Children.Add(Muted("Nenhum comando a rodar neste script.")); return; }
        _cmdList.Children.Add(Muted($"{cmds.Count:N0} comando(s) a rodar" + (check.DangerCount > 0 ? $" · ⚠ {check.DangerCount:N0} destrutivo(s)" : "")));
        foreach (var c in cmds.Take(300)) _cmdList.Children.Add(CommandCard(c));
        if (cmds.Count > 300) _cmdList.Children.Add(Muted($"… e mais {cmds.Count - 300:N0} comando(s). Use Copiar comandos ou Gerar .sql único para levar todos."));
    }

    private UIElement CommandCard(CheckedCommand c)
    {
        var copy = new Button { Content = "Copiar", Height = 24, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        System.Windows.Automation.AutomationProperties.SetName(copy, "Copiar este comando");
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(c.Cmd.Text.Trim()); SetStatus("Comando copiado."); }
            catch (System.Runtime.InteropServices.ExternalException) { SetStatus("Não foi possível copiar o comando."); }
        };
        var tag = new TextBlock { Text = c.StateText, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 2) };
        tag.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
        var text = new TextBlock { Text = c.Cmd.Preview, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 13, TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var inner = new StackPanel();
        inner.Children.Add(tag);
        inner.Children.Add(text);
        if (c.Danger is not null)
        {
            var d = new TextBlock { Text = "⚠ " + c.Danger, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            d.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            inner.Children.Add(d);
        }
        var dock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(copy, Dock.Right);
        dock.Children.Add(copy);
        dock.Children.Add(inner);
        var card = new Border { Child = dock, Padding = new Thickness(10, 6, 8, 6), Margin = new Thickness(0, 0, 0, 6), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.BorderBrushProperty, c.Danger is null ? "BorderBrush" : "DangerBrush");
        card.SetResourceReference(Border.BackgroundProperty, c.Danger is null ? "SurfaceAltBrush" : "DangerSoftBrush");
        return card;
    }

    private void LoadFull(ScriptRow? row)
    {
        if (row is null) { _full.Text = ""; return; }
        try
        {
            var t = row.ReadText();
            _full.Text = t.Length > 300000 ? t[..300000] + "\r\n… (cortado: abra o script para ver tudo)" : t;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _full.Text = "Não foi possível ler o script: " + ex.Message; }
    }

    private static GroupStyle BuildGroupStyle(int mode)
    {
        var exp = new FrameworkElementFactory(typeof(Expander));
        exp.SetValue(Expander.IsExpandedProperty, true);
        exp.SetValue(Control.FontWeightProperty, FontWeights.SemiBold);
        var mb = new System.Windows.Data.MultiBinding { StringFormat = mode == 1 ? "Versão {0} — {1} script(s)" : "{0} — {1} script(s)" };
        mb.Bindings.Add(new System.Windows.Data.Binding("Name"));
        mb.Bindings.Add(new System.Windows.Data.Binding("ItemCount"));
        exp.SetBinding(Expander.HeaderProperty, mb);
        exp.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
        var style = new Style(typeof(GroupItem));
        style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(GroupItem)) { VisualTree = exp }));
        return new GroupStyle { ContainerStyle = style };
    }

    private void ApplyGrouping()
    {
        if (_view is null) return;
        _view.GroupDescriptions.Clear();
        _grid.GroupStyle.Clear();
        _grid.GroupStyle.Add(BuildGroupStyle(s_groupMode));
        if (ScriptsPlan.GroupProperty(s_groupMode) is { } prop) _view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(prop));
    }

    // ---------------------------------------------------------------- etapas, avisos e tempo

    private async Task RunNextAsync()
    {
        switch (_nextAction)
        {
            case NextAction.PickVersions: SetConfigVisible(true); _cfgTabs.SelectedIndex = 0; _vFind.Focus(); break;
            case NextAction.Scan: await ScanAsync(); break;
            case NextAction.Generate: ExportSql(); break;
            case NextAction.MarkRun: MarkRun(); break;
        }
    }

    private void UpdateSteps()
    {
        if (_stepBoxes.Count == 0) return;
        var include = _incUnverif.IsChecked == true;
        var dbOk = SelectedDatabase is not null || _allFolders.Any(i => i.Checked && i.Database.Length > 0);
        var info = ScriptsView.Next(_allFolders.Count(i => i.Checked), dbOk, _scanned, _rows.Count(r => r.NeedsRun(include)), _exported.Any(r => r.Database is not null));
        for (var i = 0; i < _stepBoxes.Count; i++)
        {
            var (box, text) = _stepBoxes[i];
            var done = i < info.Index;
            var cur = i == info.Index;
            text.Text = (done ? "✓ " : $"{i + 1}. ") + ScriptsView.Steps[i];
            box.SetResourceReference(Border.BackgroundProperty, cur ? "PrimarySoftBrush" : "SurfaceAltBrush");
            box.SetResourceReference(Border.BorderBrushProperty, cur ? "PrimaryBrush" : "SurfaceAltBrush");
            text.SetResourceReference(TextBlock.ForegroundProperty, cur ? "PrimaryBrush" : done ? "SuccessBrush" : "TextMutedBrush");
            System.Windows.Automation.AutomationProperties.SetName(box, $"Etapa {i + 1}: {ScriptsView.Steps[i]}" + (cur ? " (atual)" : done ? " (feita)" : ""));
        }
        _next.Content = info.Text;
        _nextAction = info.Action;
        _next.IsEnabled = _scan.IsEnabled;
    }

    private IEnumerable<FolderItem> VisibleFolders() => _allFolders.Where(f => ScriptsView.VersionMatches(f.Name, _vFind.Text)).ToList();

    private void UpdateVersionCounter() => _vCount.Text = ScriptsView.VersionCounter(_allFolders.Count(f => f.Checked), _allFolders.Count);

    private void OnFolderChanged() { UpdateVersionCounter(); UpdateSteps(); }

    private void AddFolder(FolderItem item)
    {
        item.Changed = OnFolderChanged;
        _allFolders.Add(item);
        _folders.Items.Add(item);
    }

    private void ShowBanner(string text, string kind, params (string Label, Action Do)[] actions)
    {
        _undoTimer?.Stop();
        _undo = new();
        var (bg, br) = kind switch
        {
            "bad" => ("DangerSoftBrush", "DangerBrush"), "warn" => ("WarningSoftBrush", "WarningBrush"),
            "ok" => ("SuccessSoftBrush", "SuccessBrush"), _ => ("SurfaceAltBrush", "BorderBrush")
        };
        _banner.SetResourceReference(Border.BackgroundProperty, bg);
        _banner.SetResourceReference(Border.BorderBrushProperty, br);
        _bannerText.Text = text;
        System.Windows.Automation.AutomationProperties.SetName(_banner, text);
        _bannerActions.Children.Clear();
        foreach (var (label, act) in actions)
        {
            var b = new Button { Content = label, Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0) };
            b.Click += (_, _) => act();
            _bannerActions.Children.Add(b);
        }
        var x = new Button { Content = "✕", Width = 28, Height = 28, MinHeight = 0, Margin = new Thickness(8, 0, 0, 0), ToolTip = "Fechar o aviso" };
        System.Windows.Automation.AutomationProperties.SetName(x, "Fechar o aviso");
        x.Click += (_, _) => HideBanner();
        _bannerActions.Children.Add(x);
        _banner.Visibility = Visibility.Visible;
    }

    private void HideBanner()
    {
        _undoTimer?.Stop();
        _undo = new();
        _banner.Visibility = Visibility.Collapsed;
    }

    private void ScanBanners(List<string> problems, int toRun, bool compared)
    {
        var lines = new List<string>();
        var acts = new List<(string, Action)>();
        var kind = "info";
        if (_rows.Count == 0)
        {
            ShowBanner("Nenhum .sql encontrado nas versões marcadas. Confira a pasta das versões e a subpasta dos scripts (padrão SCRIPTS).", "warn",
                ("Abrir configuração", () => SetConfigVisible(true)));
            return;
        }
        if (_absent.Count > 0)
        {
            lines.Add($"{_absent.Count} tabela(s) usada(s) pelos scripts não existe(m) no banco.");
            kind = "bad";
            acts.Add(("Ver tabelas ausentes", ShowAbsent));
        }
        if (problems.Count > 0)
        {
            lines.Add($"{problems.Count} problema(s) ao ler: {problems[0]}" + (problems.Count > 1 ? " …" : ""));
            if (kind != "bad") kind = "warn";
            acts.Add(("Ver problemas", () => ShowTextWindow("Problemas da varredura", string.Join("\r\n", problems), "problemas.txt")));
        }
        if (_deltaText.Length > 0)
        {
            lines.Insert(0, _deltaText);
            if (lines.Count == 1 && compared && toRun == 0) lines.Add("Nada a rodar: os scripts já estão aplicados, marcados como rodados ou não dependem do banco.");
        }
        if (lines.Count == 0)
        {
            if (compared && toRun == 0) ShowBanner("Nada a rodar: os scripts já estão aplicados no banco, marcados como rodados ou não dependem dele.", "ok");
            else HideBanner();
            return;
        }
        ShowBanner(string.Join(" ", lines), kind, acts.ToArray());
    }

    private void StartTicker()
    {
        _watch.Restart();
        _elapsed.Text = "Tempo: 00:00";
        _elapsed.Visibility = Visibility.Visible;
        _tick ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _tick.Tick -= OnTick;
        _tick.Tick += OnTick;
        _tick.Start();
    }

    private void OnTick(object? sender, EventArgs e) => _elapsed.Text = "Tempo: " + ScriptsView.Elapsed(_watch.Elapsed);

    private void StopTicker()
    {
        _tick?.Stop();
        _watch.Stop();
        _elapsed.Visibility = Visibility.Collapsed;
    }

    private void ShowHelp() => MessageBox.Show(this, ScriptsView.HelpText(), "Scripts a rodar: atalhos e ajuda", MessageBoxButton.OK, MessageBoxImage.Information);

    private void ShowUndo(List<(string Db, ScriptRow Row)> list, int count)
    {
        ShowBanner(ScriptsView.UndoText(count) + " Dá para desfazer por 15 s.", "ok", ("Desfazer", UndoMark));
        _undo = list;
        _undoTimer ??= new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _undoTimer.Tick -= OnUndoExpired;
        _undoTimer.Tick += OnUndoExpired;
        _undoTimer.Stop();
        _undoTimer.Start();
    }

    private void OnUndoExpired(object? sender, EventArgs e) => HideBanner();

    private void UndoMark()
    {
        var list = _undo;
        if (list.Count == 0) return;
        try
        {
            foreach (var (db, row) in list) { _runStore.Unmark(_scanServer, db, row); row.RunMark = null; }
            foreach (var db in list.Select(x => x.Db).Distinct(StringComparer.OrdinalIgnoreCase)) ScriptChecker.MarkRepeated(RowsOf(db));
            _exported = _undoExported;
            _markRun.IsEnabled = _exported.Any(r => r.Database is not null);
            _grid.Items.Refresh();
            BuildFilter(keep: true);
            _sql.IsEnabled = _rows.Any(r => r.NeedsRun() || r.HasSuggestions);
            RefreshWizard();
            HideBanner();
            SetStatus($"Marcação desfeita: {list.Count:N0} script(s) voltaram para a lista.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus("Não foi possível gravar o registro: " + ex.Message);
        }
    }

    private static void OpenFolderOf(string file)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { AppLog.Warn("Scripts: não abriu a pasta.", ex); }
    }

    /// <summary>Mostra, por banco, o texto que sera gravado (e quantos comandos e destrutivos). So texto: nada e executado.</summary>
    // ---------------------------------------------------------------- colunas, conjuntos, busca no conteudo e assistente

    private void ApplyColumns()
    {
        foreach (var c in _grid.Columns)
            if (c.Header is string h && ScriptsPlan.OptionalColumns.Contains(h))
                c.Visibility = s_hiddenCols.Contains(h) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowColumnsMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _colsBtn };
        foreach (var name in ScriptsPlan.OptionalColumns)
        {
            var item = new MenuItem { Header = name, IsCheckable = true, IsChecked = !s_hiddenCols.Contains(name), StaysOpenOnClick = true };
            item.Click += (_, _) =>
            {
                if (item.IsChecked) s_hiddenCols.Remove(name); else s_hiddenCols.Add(name);
                ApplyColumns();
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void SaveSet()
    {
        var picked = Items.Where(i => i.Checked).ToList();
        if (picked.Count == 0) { SetStatus("Marque as versões que formam o conjunto antes de salvar."); return; }
        var name = InputDialog.Prompt(this, "Salvar conjunto de versões", "Nome do conjunto (ex.: Fechamento 379.48):");
        if (string.IsNullOrWhiteSpace(name)) return;
        ScriptsPlan.SaveSet(_settings.ScriptsSets, name, picked.Select(i => (i.Name, i.Database)));
        _save();
        SetStatus($"Conjunto \"{name.Trim()}\" salvo com {picked.Count:N0} versão(ões). Guarda só os nomes das versões e o banco de cada uma, sem senhas.");
    }

    private void ShowSetsMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _setMenu };
        if (_settings.ScriptsSets.Count == 0)
            menu.Items.Add(new MenuItem { Header = "Nenhum conjunto salvo: marque versões e use Salvar seleção como…", IsEnabled = false });
        foreach (var (name, set) in _settings.ScriptsSets.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase).ToList())
        {
            var item = new MenuItem { Header = ScriptsPlan.SetLabel(name, set.Count) };
            var apply = new MenuItem { Header = "Aplicar (marca essas versões)" };
            apply.Click += (_, _) => ApplySet(name, set);
            var del = new MenuItem { Header = "Excluir este conjunto" };
            del.Click += (_, _) => { _settings.ScriptsSets.Remove(name); _save(); SetStatus($"Conjunto \"{name}\" excluído."); };
            item.Items.Add(apply);
            item.Items.Add(del);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void ApplySet(string name, Dictionary<string, string> set)
    {
        var missing = set.Keys.Where(v => !_allFolders.Any(f => f.Name.Equals(v, StringComparison.OrdinalIgnoreCase))).ToList();
        foreach (var f in _allFolders)
        {
            var hit = set.TryGetValue(f.Name, out var db);
            f.Checked = hit;
            if (hit) f.Database = db ?? "";
        }
        _folders.Items.Refresh();
        UpdateVersionCounter();
        UpdateSteps();
        SetStatus($"Conjunto \"{name}\" aplicado: {set.Count - missing.Count:N0} versão(ões) marcada(s)" + (missing.Count > 0 ? $"; não existem nesta pasta: {string.Join(", ", missing)}." : "."));
    }

    private void UpdateEmpty()
    {
        var shown = _view is null ? 0 : _view.Cast<object>().Count();
        var t = ScriptsPlan.EmptyText(_scanned, _rows.Count, shown, !_scan.IsEnabled);
        _emptyMsg.Text = t;
        _emptyMsg.Visibility = t.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task LoadTextsAsync()
    {
        if (!_scan.IsEnabled || _rows.Count == 0) return;
        var todo = _rows.Where(r => !r.Duplicate && !_texts.ContainsKey(r.Path)).ToList();
        if (todo.Count == 0) { ApplyFilter(); return; }
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _progress.Visibility = Visibility.Visible;
        _progress.IsIndeterminate = false;
        _progress.Maximum = todo.Count;
        _progress.Value = 0;
        _cancel.Visibility = Visibility.Visible;
        var got = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
        var done = 0;
        IProgress<int> progress = new Progress<int>(n => { _progress.Value = n; SetStatus($"Lendo o conteúdo dos .sql: {n:N0} de {todo.Count:N0}…"); });
        try
        {
            await Task.Run(() => Parallel.ForEach(todo, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, r =>
            {
                try { var t = r.ReadText(); got[r.Path] = t.Length > 200000 ? t[..200000] : t; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { got[r.Path] = ""; }
                var n = Interlocked.Increment(ref done);
                if (n % 25 == 0 || n == todo.Count) progress.Report(n);
            }), ct);
            foreach (var kv in got) _texts[kv.Key] = kv.Value;
            SetStatus($"Conteúdo de {todo.Count:N0} script(s) lido: a busca texto: já vale para todos.");
        }
        catch (OperationCanceledException)
        {
            foreach (var kv in got) _texts[kv.Key] = kv.Value;
            SetStatus("Leitura cancelada: a busca texto: usa só o que já foi lido.");
        }
        finally
        {
            _progress.Visibility = Visibility.Collapsed;
            _cancel.Visibility = Visibility.Collapsed;
            ApplyFilter();
        }
    }

    private void RefreshWizard() =>
        _wizard.IsEnabled = _scanned && _scanDatabases.Count > 0 && ScriptsPlan.RunQueue(_rows, _incUnverif.IsChecked == true).Count > 0;

    /// <summary>Marca um script como rodado (so o registro do app); devolve false se nao deu.</summary>
    private bool MarkOne(ScriptRow r)
    {
        if (r.Database is not { } db || r.RunMark is not null || r.Duplicate) return false;
        try
        {
            _runStore.Mark(_scanServer, db, new[] { r }, DateTime.Now);
            var rows = RowsOf(db);
            _runStore.Apply(_scanServer, db, rows);
            ScriptChecker.MarkRepeated(rows);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatus("Não foi possível gravar o registro: " + ex.Message);
            return false;
        }
        AppLog.Info($"Script marcado como rodado em {_scanServer} / {db}: {r.Name}.");
        _grid.Items.Refresh();
        BuildFilter(keep: true);
        _sql.IsEnabled = _rows.Any(x => x.NeedsRun() || x.HasSuggestions);
        RefreshWizard();
        UpdateRowButtons();
        UpdateSteps();
        return true;
    }

    private static string CommandText(SqlCommand c)
    {
        var t = c.Text.Trim();
        return c.Delimiter is null ? (t.EndsWith(';') ? t : t + ";") : $"DELIMITER {c.Delimiter}\r\n{t}\r\n{c.Delimiter}\r\nDELIMITER ;";
    }

    /// <summary>Assistente "Rodar em ordem": um script por vez; o app so copia o texto e guarda o registro, nada vai ao banco.</summary>
    private void RunWizard()
    {
        var include = _incUnverif.IsChecked == true;
        var queue = ScriptsPlan.RunQueue(_rows, include);
        if (queue.Count == 0) { SetStatus("Nada na fila: nenhum script tem comando a rodar."); return; }
        var total = queue.Count;
        var at = 0;
        var marked = 0;
        var win = new Window
        {
            Title = "Rodar em ordem", Owner = this, Width = 880, Height = 640, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, FontFamily = FontFamily, FontSize = 13
        };
        win.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        win.SetResourceReference(ForegroundProperty, "TextBrush");
        ThemeManager.Attach(win);
        var head = new TextBlock { FontSize = 17, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var meta = new TextBlock { Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
        meta.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var dep = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
        dep.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        var bar = new ProgressBar { Height = 8, Margin = new Thickness(0, 10, 0, 10), Maximum = total };
        var box = new TextBox
        {
            IsReadOnly = true, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 13,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(8, 6, 8, 6)
        };
        System.Windows.Automation.AutomationProperties.SetName(box, "Comandos do script atual");
        var note = new TextBlock { Text = "Copie os comandos, cole no Workbench e rode lá. Depois marque como rodado para ir ao próximo. O app não roda nada no banco: a marca é só um registro neste computador.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
        note.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var copy = new Button { Content = "Copiar comandos", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0) };
        var markNext = new Button { Content = "Marcar como rodado e ir para o próximo", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        markNext.SetResourceReference(StyleProperty, "PrimaryButton");
        var skip = new Button { Content = "Pular", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0) };
        var closeBtn = new Button { Content = "Fechar", Width = 90, Height = 34, IsCancel = true };
        ExplainDisabled(markNext, "este script não tem banco definido");

        void Show()
        {
            _deps = ScriptsPlan.Dependencies(_rows);
            if (at >= queue.Count)
            {
                head.Text = "Fila concluída";
                meta.Text = $"{marked:N0} script(s) marcado(s) como rodados. Varra de novo para conferir com o banco.";
                dep.Text = "";
                box.Text = "";
                bar.Value = total;
                copy.IsEnabled = markNext.IsEnabled = skip.IsEnabled = false;
                return;
            }
            var r = queue[at];
            bar.Value = at;
            head.Text = $"{ScriptsPlan.QueueProgress(at + 1, total)} · {r.Name}";
            meta.Text = $"Versão {r.Version} · banco {r.Database ?? "(sem banco)"} · {ScriptsView.PendingCommands(r):N0} comando(s) a rodar";
            dep.Text = ScriptsPlan.DependencyText(ScriptsPlan.DependenciesOf(_deps, r));
            var cmds = r.Check is null ? new List<CheckedCommand>() : ScriptsView.ToRun(r.Check, include);
            var text = string.Join("\r\n\r\n", cmds.Select(c => (c.Danger is not null ? "-- ATENCAO: " + ScriptScanner.Ascii(c.Danger) + "\r\n" : "") + CommandText(c.Cmd)));
            if (r.Check is not null && r.Check.Commands.Any(c => c.PendingTableAbsent))
                text += (text.Length > 0 ? "\r\n\r\n" : "") + "-- Estes comandos usam tabela que ainda não existe (rode antes o script indicado acima):\r\n" +
                        string.Join("\r\n", r.Check.Commands.Where(c => c.PendingTableAbsent).Select(c => "-- " + c.Cmd.Preview));
            box.Text = text;
            copy.IsEnabled = cmds.Count > 0;
            markNext.IsEnabled = r.Database is not null;
            skip.IsEnabled = true;
        }

        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(box.Text); copy.Content = "Copiado"; }
            catch (System.Runtime.InteropServices.ExternalException) { copy.Content = "Não copiou"; }
        };
        markNext.Click += (_, _) => { if (MarkOne(queue[at])) marked++; at++; copy.Content = "Copiar comandos"; Show(); };
        skip.Click += (_, _) => { at++; copy.Content = "Copiar comandos"; Show(); };
        var top = new StackPanel();
        top.Children.Add(head); top.Children.Add(meta); top.Children.Add(dep); top.Children.Add(bar);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        buttons.Children.Add(copy); buttons.Children.Add(markNext); buttons.Children.Add(skip); buttons.Children.Add(closeBtn);
        var lower = new StackPanel();
        lower.Children.Add(note); lower.Children.Add(buttons);
        var grid = new Grid { Margin = new Thickness(16) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(box, 1); Grid.SetRow(lower, 2);
        grid.Children.Add(top); grid.Children.Add(box); grid.Children.Add(lower);
        win.Content = grid;
        Show();
        win.ShowDialog();
        SetStatus($"Assistente: {marked:N0} de {total:N0} script(s) marcado(s) como rodados (só o registro; nada foi executado no banco).");
        RefreshWizard();
    }

    private bool ConfirmSqlPreview(List<(string? Db, byte[] Data)> outputs)
    {
        var win = new Window
        {
            Title = "Prévia do .sql único", Owner = this, Width = 900, Height = 640, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, FontFamily = FontFamily, FontSize = 13
        };
        win.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        win.SetResourceReference(ForegroundProperty, "TextBrush");
        ThemeManager.Attach(win);
        var tabs = new TabControl();
        tabs.SetResourceReference(StyleProperty, "PageTabs");
        tabs.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "PageTab");
        var texts = new List<string>();
        var sectionText = new List<Func<string>>();
        foreach (var (db, data) in outputs)
        {
            var text = DecodeSql(data).TrimStart('\uFEFF');
            texts.Add(text);
            var (cmds, danger) = ScriptsView.PreviewStats(text);
            var shown = text.Length > 400000 ? text[..400000] + "\r\n-- … (prévia cortada; o arquivo gravado leva tudo)" : text;
            var box = new TextBox
            {
                Text = shown, IsReadOnly = true, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 13,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Height = double.NaN, VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch, Padding = new Thickness(8, 6, 8, 6)
            };
            System.Windows.Automation.AutomationProperties.SetName(box, "Prévia do .sql de " + (db ?? "sem banco"));
            var sections = ScriptsPlan.PreviewSections(text);
            var list = new ListBox { Width = 290, Margin = new Thickness(0, 0, 8, 0) };
            System.Windows.Automation.AutomationProperties.SetName(list, "Scripts do .sql");
            var onlyBad = new CheckBox { Content = "Só destrutivos (DROP, TRUNCATE, DELETE)", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            var info = new TextBlock { Text = ScriptsPlan.VerbText(ScriptsPlan.VerbCounts(text)), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            info.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            var texts2 = new List<string>();
            void Fill()
            {
                var only = onlyBad.IsChecked == true;
                list.Items.Clear();
                texts2.Clear();
                void Add(string label, string body, bool bad)
                {
                    var li = new ListBoxItem { Content = label };
                    if (bad) li.SetResourceReference(ForegroundProperty, "DangerBrush");
                    list.Items.Add(li);
                    texts2.Add(body);
                }
                Add($"Tudo · {cmds:N0} comando(s)" + (danger > 0 ? $" · ⚠ {danger:N0}" : ""), only ? ScriptsPlan.OnlyDestructive(text) : shown, danger > 0);
                foreach (var s in sections)
                {
                    if (only && s.Destructive == 0) continue;
                    Add($"{s.Title} · {s.Commands:N0} cmd" + (s.Destructive > 0 ? $" · ⚠ {s.Destructive:N0}" : ""), only ? ScriptsPlan.OnlyDestructive(s.Text) : s.Text, s.Destructive > 0);
                }
                list.SelectedIndex = 0;
            }
            list.SelectionChanged += (_, _) => { if (list.SelectedIndex >= 0 && list.SelectedIndex < texts2.Count) box.Text = texts2[list.SelectedIndex]; };
            onlyBad.Click += (_, _) => Fill();
            Fill();
            var topBar = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = true };
            DockPanel.SetDock(onlyBad, Dock.Right);
            topBar.Children.Add(onlyBad);
            topBar.Children.Add(info);
            var body = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(topBar, Dock.Top);
            DockPanel.SetDock(list, Dock.Left);
            body.Children.Add(topBar);
            body.Children.Add(list);
            body.Children.Add(box);
            sectionText.Add(() => box.Text);
            tabs.Items.Add(new TabItem { Header = ScriptsView.PreviewTitle(db, cmds, danger), Content = body });
        }
        var note = new TextBlock { Text = "Esta é só a prévia do texto que será gravado. Nada é executado em nenhum banco: você roda o arquivo no Workbench.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        note.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var ok = new Button { Content = "Gravar…", Height = 34, Padding = new Thickness(18, 0, 18, 0), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        ok.SetResourceReference(StyleProperty, "PrimaryButton");
        var copy = new Button { Content = "Copiar este", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0) };
        var copySec = new Button { Content = "Copiar esta seção", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0) };
        copySec.Click += (_, _) =>
        {
            try { Clipboard.SetText(sectionText[Math.Max(0, tabs.SelectedIndex)]()); copySec.Content = "Copiado"; }
            catch (System.Runtime.InteropServices.ExternalException) { copySec.Content = "Não copiou"; }
        };
        var cancel = new Button { Content = "Cancelar", Width = 90, Height = 34, IsCancel = true };
        var result = false;
        ok.Click += (_, _) => { result = true; win.Close(); };
        cancel.Click += (_, _) => win.Close();
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(texts[Math.Max(0, tabs.SelectedIndex)]); copy.Content = "Copiado"; }
            catch (System.Runtime.InteropServices.ExternalException) { copy.Content = "Não copiou"; }
        };
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        bar.Children.Add(copySec); bar.Children.Add(copy); bar.Children.Add(ok); bar.Children.Add(cancel);
        var grid = new Grid { Margin = new Thickness(16) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(tabs, 1); Grid.SetRow(bar, 2);
        grid.Children.Add(note); grid.Children.Add(tabs); grid.Children.Add(bar);
        win.Content = grid;
        win.ShowDialog();
        return result;
    }

    private IEnumerable<FolderItem> Items => _allFolders;

    private void SetAll(bool value)
    {
        foreach (var i in VisibleFolders()) i.Checked = value;
        _folders.Items.Refresh();
        UpdateVersionCounter();
        UpdateSteps();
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
        _allFolders.Clear();
        if (!Directory.Exists(path))
        {
            SetStatus("A pasta não existe ou não está acessível: " + path);
            return;
        }
        var saved = new HashSet<string>(_settings.ScriptsFolders, StringComparer.OrdinalIgnoreCase);
        var same = string.Equals(path, _settings.ScriptsRoot, StringComparison.OrdinalIgnoreCase);
        foreach (var name in ScriptsView.OrderVersions(ScriptScanner.ListFolders(path)))
            AddFolder(new FolderItem
            {
                Name = name,
                Checked = same && saved.Contains(name),
                Database = same && _settings.ScriptsDatabases.TryGetValue(name, out var chosenDb) ? chosenDb : ""
            });
        UpdateVersionCounter();
        UpdateSteps();
        SetStatus(_allFolders.Count == 0 ? "Não há subpastas nessa pasta." : $"{_allFolders.Count} pasta(s). Marque as versões e clique em Varrer.");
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
        if (_allFolders.Count > 0)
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
        _texts.Clear();
        _deltaText = "";
        _markRun.IsEnabled = false;
        _absent = new();
        _absentBtn.IsEnabled = false;

        _scan.IsEnabled = false;
        _scanned = false;
        HideBanner();
        StartTicker();
        _cancel.Visibility = Visibility.Visible;
        _csv.IsEnabled = _csvCmd.IsEnabled = _sql.IsEnabled = false;
        _grid.ItemsSource = null;
        _view = null;
        _cards.Visibility = Visibility.Collapsed;
        _progress.Visibility = Visibility.Visible;
        _progress.IsIndeterminate = true;
        SetStatus($"Listando os scripts de {chosen.Count} versão(ões)…");
        UpdateSteps();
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
                foreach (var f in _allFolders) f.Resolved = _rows.FirstOrDefault(r => r.Version == f.Name)?.Database ?? "";
                var groups = _rows.Where(r => !r.Duplicate && r.Database is not null)
                    .GroupBy(r => r.Database!, StringComparer.OrdinalIgnoreCase).Select(g => (Db: g.Key, Items: g.ToList())).ToList();
                dbNames = groups.Select(g => g.Db).ToList();
                var total = groups.Sum(g => g.Items.Count);
                _progress.Maximum = Math.Max(1, total);
                _progress.Value = 0;
                var done = 0;
                var gi = 0;
                foreach (var (db, items) in groups)
                {
                    gi++;
                    reading = db;
                    _progress.IsIndeterminate = true;
                    SetStatus($"Lendo a estrutura do banco {db} ({gi} de {groups.Count})…");
                    var schema = await MySqlSchema.LoadAsync(host, port, user, pass, db, ct);
                    _progress.IsIndeterminate = false;
                    using var probe = checkData ? new MySqlProbe(host, port, user, pass, db, ct) : null;
                    DataQuery? dataQuery = probe is null ? null : probe.Query;
                    IProgress<int> progress = new Progress<int>(n =>
                    {
                        _progress.Value = n;
                        var eta = ScriptsPlan.Remaining(n, total, _watch.Elapsed);
                        SetStatus($"Conferindo os scripts com o banco {db}: {n:N0} de {total:N0}" + (eta.Length > 0 ? " · " + eta : "") + "…");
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
            _scanned = true;
            _deps = ScriptsPlan.Dependencies(_rows);
            foreach (var dr in _rows) dr.OrderMark = ScriptsPlan.DependenciesOf(_deps, dr).Count > 0 ? "⛓ depende" : "";
            var snapNow = ScriptsPlan.Snapshot(_rows);
            var snapKey = string.Join("|", chosen.OrderBy(c => c, StringComparer.OrdinalIgnoreCase)) + "#" + string.Join("|", dbNames);
            _deltaText = _prevSnap is not null && _prevKey == snapKey ? ScriptsPlan.DeltaText(ScriptsPlan.Compare(_prevSnap, snapNow), DateTime.Now - _prevAt) : "";
            _prevSnap = snapNow; _prevAt = DateTime.Now; _prevKey = snapKey;
            _grid.ItemsSource = _rows;
            _view = System.Windows.Data.CollectionViewSource.GetDefaultView(_rows);
            _view.Filter = Matches;
            ApplyGrouping();
            BuildFilter(keep: false);
            var toRun = _rows.Count(r => r.NeedsRun());
            var text = Summary(dbNames, chosen.Count);
            if (_absent.Count > 0) text += $" {_absent.Count} tabela(s) usada(s) pelos scripts não existe(m) no banco (botão Tabelas ausentes).";
            text += $" (levou {ScriptsView.Elapsed(_watch.Elapsed)})";
            if (problems.Count > 0) text += Environment.NewLine + string.Join(" | ", problems);
            SetStatus(text);
            _csv.IsEnabled = _rows.Count > 0;
            _csvCmd.IsEnabled = dbNames.Count > 0 && _rows.Count > 0;
            _absentBtn.IsEnabled = _absent.Count > 0;
            _sql.IsEnabled = toRun > 0 || _rows.Any(r => r.HasSuggestions);
            RefreshWizard();
            _detail.Text = "";
            SetConfigVisible(false);
            AppLog.Info($"Scripts a rodar: {_rows.Count} em {chosen.Count} versão(ões), {toRun} a rodar, {problems.Count} problema(s).");
            ScanBanners(problems, toRun, wantsCompare);
            _folders.Items.Refresh();
            // so abre o alerta sozinho quando ha tabela comum ausente; so historico (DEL_/_DEL) fica no botao Tabelas ausentes
            if (_absent.Any(a => !a.IsHistory)) ShowCreates();
        }
        catch (OperationCanceledException)
        {
            _rows = new();
            _scanned = false;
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
            StopTicker();
            UpdateCards();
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
        if (_spec.IsEmpty) return true;
        string? tx = null;
        if (_spec.NeedsText) _texts.TryGetValue(r.Path, out tx);
        return ScriptsPlan.Matches(r, _spec, tx);
    }

    private void ApplyFilter()
    {
        _spec = ScriptsPlan.ParseSearch(_find.Text);
        if (_view is null) return;
        _view.Refresh();
        _shown.Text = $"mostrando {_view.Cast<object>().Count():N0} de {_rows.Count:N0}";
        if (_spec.NeedsText && _rows.Any(r => !r.Duplicate && !_texts.ContainsKey(r.Path))) _shown.Text += " · Enter lê o conteúdo dos .sql";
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

    private void MarkRun() => MarkRows(_exported);

    private void MarkRows(List<ScriptRow> source)
    {
        var groups = source.Where(r => r.Database is not null && r.RunMark is null && !r.Duplicate).GroupBy(r => r.Database!, StringComparer.OrdinalIgnoreCase).ToList();
        if (groups.Count == 0) return;
        var count = groups.Sum(g => g.Count());
        var where = groups.Count == 1 ? $"no banco {groups[0].Key}" : $"nos bancos {string.Join(", ", groups.Select(g => g.Key))}";
        var ask = MessageBox.Show(this,
            $"Marcar {count} script(s) como já rodados {where}?{Environment.NewLine}{Environment.NewLine}" +
            "Eles saem das próximas varreduras desse banco. É só um registro neste computador: nada é executado nem alterado no banco.",
            "Marcar como rodados", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (ask != MessageBoxResult.Yes) return;
        var undoList = groups.SelectMany(g => g.Select(r => (Db: g.Key, Row: r))).ToList();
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
            _undoExported = _exported;
            _exported = _exported.Except(source).ToList();
            _markRun.IsEnabled = _exported.Any(r => r.Database is not null);
            _sql.IsEnabled = _rows.Any(r => r.NeedsRun() || r.HasSuggestions);
            RefreshWizard();
            UpdateRowButtons();
            UpdateSteps();
            ShowUndo(undoList, count);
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
            RefreshWizard();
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
        if (!ConfirmSqlPreview(outputs)) { SetStatus("Geração cancelada: nada foi gravado."); return; }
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
            var firstFile = written[0];
            ShowBanner((written.Count == 1 ? $"Gravado: {firstFile}." : $"Gravados {written.Count} arquivos em {Path.GetDirectoryName(firstFile)}.") + " Depois de rodar no Workbench, marque como rodados.", "ok",
                ("Abrir pasta", () => OpenFolderOf(firstFile)),
                ("Copiar caminho", () => { try { Clipboard.SetText(string.Join(Environment.NewLine, written)); SetStatus("Caminho copiado."); } catch (System.Runtime.InteropServices.ExternalException) { SetStatus("Não foi possível copiar o caminho."); } }),
                ("Marcar como rodados", MarkRun));
            UpdateSteps();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus("Não foi possível gravar o .sql: " + ex.Message); }
    }
}
