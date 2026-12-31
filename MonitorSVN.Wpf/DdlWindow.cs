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
using static MonitorSVN.LibDialogKit;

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

    private sealed record TrackRow(int Req, string Version, string Database, IReadOnlyList<string> ObjectList, string Author, string DateText, string Folder, DateTime When)
    {
        public string Objects => string.Join(", ", ObjectList);
        /// <summary>Os dois primeiros objetos e "+N" com o resto; o texto inteiro vai no tooltip e no detalhe.</summary>
        public string ObjectsShort => ObjectList.Count <= 2 ? Objects : string.Join(", ", ObjectList.Take(2)) + $" +{ObjectList.Count - 2}";
        public bool Matches(DdlSearchSpec spec) => DdlPlan.Matches(spec, Req, Version, Database, Author, Objects);
        public string ReqText => Req.ToString();
        public string DatabaseText => string.IsNullOrEmpty(Database) ? "(sem banco)" : Database;
        public string AgeText => DdlPlan.AgeText(When, DateTime.Now);
        public int Level => DdlPlan.Level(When, DateTime.Now);
        public string LevelText => DdlPlan.LevelText(Level);
    }

    private readonly AppSettings _settings;
    private readonly string _dataFolder;
    private readonly TextBox _req = new() { Width = 130, Height = 32, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Número do requisito (Req.)" };
    private readonly Button _explain = new() { Content = "Explicar", Width = 100, Height = 34, ToolTip = "Mostra o que o monitor faz com o requisito (Enter ou Ctrl+Enter)" };
    private readonly MenuItem _generate = new() { Header = "Gerar script deste requisito",
        ToolTip = "Gera o arquivo .sql dos comandos pendentes do requisito (por banco). Só lê; não executa nada." };
    private readonly MenuItem _generateAll = new() { Header = "Gerar todos pendentes",
        ToolTip = "Gera de uma vez o script de todos os requisitos ainda não aplicados (um .sql por banco, na ordem do commit). Só lê; não executa nada." };
    private readonly Button _genBtn = new() { Content = "Gerar ▾", Width = 100, Height = 34, Margin = new Thickness(8, 0, 0, 0),
        ToolTip = "Gera o arquivo .sql do requisito ou de todos os pendentes. Só lê; não executa nada." };
    private readonly Button _histBtn = new() { Content = "▾", Width = 30, Height = 32, MinHeight = 0, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0),
        ToolTip = "Últimos requisitos consultados" };
    private readonly List<int> _history = new();
    private readonly Button _ignore = new() { Content = "Ignorar este requisito…", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), FontSize = 12.5, Margin = new Thickness(8, 0, 0, 0),
        ToolTip = "Para de conferir e avisar este requisito (ou só uma pasta de versão). Dá para desfazer." };
    private readonly Button _refresh = new() { Content = "Atualizar", Height = 34, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0), ToolTip = "Relê os acompanhamentos (F5)" };
    private readonly TextBlock _updated = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly TextBox _pendingSearch = NewSearch(DdlPlan.SearchHint);
    private readonly TextBox _appliedSearch = NewSearch(DdlPlan.SearchHint);
    private readonly TextBlock _pendingCount = new(), _appliedCount = new();
    private readonly Button _pendingClear = NewClear(), _appliedClear = NewClear(), _ignClear = NewClear();
    private readonly Button _resultMore = new() { Content = "Mais ▾", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), ToolTip = "Copiar o resultado completo ou abrir a pasta do último script" };
    private readonly TextBlock _pendingEmpty = NewEmpty(), _appliedEmpty = NewEmpty(), _ignoredEmpty = NewEmpty();
    private readonly TextBlock _pendingDetailTitle = NewDetailTitle(), _appliedDetailTitle = NewDetailTitle();
    private readonly TextBox _pendingDetail = NewDetailBox(), _appliedDetail = NewDetailBox();
    private readonly Button _appExplain = new() { Content = "Explicar", Height = 28, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), IsEnabled = false };
    private List<TrackRow> _pendingRows = new(), _appliedRows = new();

    private static ComboBox NewGroupCombo() => new() { Width = 150, Height = 32, Margin = new Thickness(8, 0, 0, 0), ToolTip = "Agrupa a tabela com cabeçalhos que recolhem (vale para as duas abas)." };
    private static TextBox NewSearch(string tip) => new() { Height = 32, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = tip };
    private static TextBlock NewEmpty() => new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center, MaxWidth = 440, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private static TextBlock NewDetailTitle() => new() { FontWeight = FontWeights.SemiBold, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private static TextBox NewDetailBox() => new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 13,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        Height = double.NaN, VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(8, 6, 8, 6)
    };
    private readonly Button _cancel = new() { Content = "Cancelar", Width = 90, Height = 34, Visibility = Visibility.Collapsed, Margin = new Thickness(12, 0, 0, 0) };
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
        Height = 280, VerticalContentAlignment = VerticalAlignment.Top
    };
    private readonly Button _copy = new() { Content = "Copiar resultado", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), FontSize = 12.5,
                                            ToolTip = "Copia a análise para mandar ao suporte" };
    private readonly Button _openFolder = new() { Content = "Abrir pasta do último script", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), FontSize = 12.5,
                                                  Margin = new Thickness(8, 0, 0, 0), IsEnabled = false, ToolTip = "Abre a pasta do último .sql gerado" };

    private readonly DataGrid _pendingGrid = ResumoWindow.NewGrid(double.PositiveInfinity);
    private readonly DataGrid _appliedGrid = ResumoWindow.NewGrid(double.PositiveInfinity);
    private readonly Button _rowExplain = new() { Content = "Explicar", Height = 28, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), IsEnabled = false };
    private readonly Button _rowGenerate = new() { Content = "Gerar script deste req", Height = 28, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };
    private readonly Button _pendingMore = new() { Content = "Copiar e exportar ▾", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _appliedMore = new() { Content = "Copiar e exportar ▾", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _rowIgnore = new() { Content = "Ignorar…", Height = 28, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };

    private sealed record IgnRow(DdlCore.State.IgnoreRule Rule)
    {
        public int Req => Rule.Req;
        public string FolderText => Rule.Folder ?? AllFolders;
        public string Note => Rule.Note;
        public string DateText => Rule.Date.LocalDateTime.ToString("dd/MM/yyyy");
        public bool Matches(string q) => q.Length == 0 || Req.ToString().Contains(q, StringComparison.OrdinalIgnoreCase) ||
            FolderText.Contains(q, StringComparison.OrdinalIgnoreCase) || Note.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class RowFilter { public string? Database; public bool Today, Mine, Late, NoAuthor; }

    private const string PendingEmptyText = "Nenhum script pendente.\nTudo que o monitor viu já foi aplicado. Atualize (F5) para reconferir.";
    private const string AppliedEmptyText = "Nenhum script aplicado registrado ainda.\nOs requisitos aparecem aqui depois que o monitor os vê aplicados.";

    // lembrado enquanto o app esta aberto: aba e tamanho da ultima vez
    private static int s_lastTab;
    private static Size? s_lastSize;

    private readonly DataGrid _ignGrid = ResumoWindow.NewGrid(double.PositiveInfinity);
    private readonly TextBox _ignSearch = NewSearch("Buscar por requisito, pasta ou motivo (Ctrl+F)");
    private readonly TextBlock _ignCount = new();
    private readonly Button _remove = new() { Content = "Voltar a conferir", Height = 34, Padding = new Thickness(14, 0, 14, 0), IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0),
        ToolTip = "Volta a conferir e avisar os requisitos selecionados (Delete). Dá para desfazer." };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };

    private readonly TextBlock _reqHint = new() { Text = "Nº do req", IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    private readonly TextBlock _reqError = new() { FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 };
    private readonly Button _reqClear = new() { Content = "✕", Width = 30, Height = 32, MinHeight = 0, Padding = new Thickness(0), Margin = new Thickness(4, 0, 0, 0), Visibility = Visibility.Collapsed, ToolTip = "Limpar o campo" };
    private readonly WrapPanel _recent = new() { MaxWidth = 300 };
    private readonly StackPanel _recentBox = new() { Margin = new Thickness(4, 0, 0, 0), Visibility = Visibility.Collapsed };
    private readonly StackPanel _genCard = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 10) };
    private readonly TextBlock _resultHint = new() { Text = "Digite o número do requisito e clique em Explicar.\nO resultado aparece aqui, por pasta de versão, com o próximo passo.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 24, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center };
    private readonly Expander _fullText = new() { Header = "Texto completo (para copiar ou mandar ao suporte)", Margin = new Thickness(0, 6, 0, 0) };
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime _runStart;
    private string _runText = "";
    private readonly WrapPanel _pendingChips = new() { Margin = new Thickness(0, 0, 0, 6) }, _appliedChips = new() { Margin = new Thickness(0, 0, 0, 6) };
    private readonly RowFilter _pendingFilter = new(), _appliedFilter = new();
    private readonly Button _pendingCopy = new() { Content = "Copiar linha", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0), IsEnabled = false, ToolTip = "Copia as linhas selecionadas" };
    private readonly Button _pendingExport = new() { Content = "Exportar CSV…", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0), ToolTip = "Salva a lista mostrada (com filtro e busca) em CSV" };
    private readonly Button _appliedCopy = new() { Content = "Copiar linha", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0), IsEnabled = false, ToolTip = "Copia as linhas selecionadas" };
    private readonly Button _appliedExport = new() { Content = "Exportar CSV…", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0), ToolTip = "Salva a lista mostrada (com filtro e busca) em CSV" };
    private readonly TextBlock _headline = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
    private readonly Button _oldestBtn = new() { Content = "Ver os mais antigos", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed,
        ToolTip = "Abre Não aplicados, com os mais antigos primeiro" };
    private readonly ComboBox _pendingGroup = NewGroupCombo(), _appliedGroup = NewGroupCombo();
    private readonly Button _rowCopyReqs = new() { Content = "Copiar nº dos req", Height = 28, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0), IsEnabled = false, ToolTip = "Copia só os números dos requisitos selecionados (ex.: 1234, 1240), para colar no chat" };
    private readonly Button _pendingCopyDetail = new() { Content = "Copiar detalhe", Height = 28, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _appliedCopyDetail = new() { Content = "Copiar detalhe", Height = 28, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _copyShort = new() { Content = "Copiar resumo", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), FontSize = 12.5, IsEnabled = false, Margin = new Thickness(0, 0, 8, 0),
        ToolTip = "Uma linha por pasta, para colar no chat ou num e-mail" };
    private DdlCore.Analysis.ReqSummary? _lastSummary;
    private int _lastReq;
    private string _lastStatusText = "";
    private string _me = "";
    private bool _syncGroup;
    private static int s_groupMode;
    private static double s_splitRatio = 0.4;
    private readonly Button _help = new() { Content = "?", Width = 34, Height = 34, MinHeight = 0, Padding = new Thickness(0), Margin = new Thickness(0, 0, 8, 0), ToolTip = "O que é cada aba e quais são os atalhos" };

    private List<DdlCore.State.IgnoreRule> _rules = [];
    private string? _lastFolder;
    private CancellationTokenSource? _cts;
    private bool _busy;

    public DdlWindow(Window owner, AppSettings settings, string dataFolder)
    {
        _settings = settings;
        _dataFolder = dataFolder;
        UiKit.StyleTool(this, "Conferência de DDL", 1020, 800, 760, 520);
        if (s_lastSize is { } saved)
        {
            var work = SystemParameters.WorkArea;
            Width = Math.Max(MinWidth, Math.Min(saved.Width, work.Width - 40));
            Height = Math.Max(MinHeight, Math.Min(saved.Height, work.Height - 40));
        }

        _explain.SetResourceReference(StyleProperty, "PrimaryButton");
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

        // ---- formulario: requisito (com historico) + acao principal + Gerar
        var form = new WrapPanel { Orientation = Orientation.Horizontal };
        var reqLabel = FieldLabel("Requisito");
        var reqRow = new StackPanel { Orientation = Orientation.Horizontal };
        var reqHost = new Grid();
        reqHost.Children.Add(_req);
        reqHost.Children.Add(_reqHint);
        reqRow.Children.Add(reqHost);
        reqRow.Children.Add(_reqClear);
        reqRow.Children.Add(_histBtn);
        _reqHint.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _reqError.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        var reqBox = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        reqBox.Children.Add(reqLabel);
        reqBox.Children.Add(reqRow);
        reqBox.Children.Add(_reqError);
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
        _fullText.Content = _output;
        AutomationProperties.SetName(_fullText, "Texto completo do resultado");
        _resultHint.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var resultStack = new StackPanel();
        resultStack.Children.Add(_resultHint);
        resultStack.Children.Add(_summary);
        resultStack.Children.Add(_genCard);
        _fullText.Visibility = Visibility.Collapsed;
        resultStack.Children.Add(_fullText);
        var resultScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = resultStack };
        var resultGrid = new Grid();
        resultGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        resultGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Place(resultGrid, resultScroll, 0, 0);
        var resultButtons = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = false };
        var resultCopies = new StackPanel { Orientation = Orientation.Horizontal };
        resultCopies.Children.Add(_copyShort);
        resultCopies.Children.Add(_resultMore);
        _resultMore.Click += (_, _) => ShowCopyMenu(_resultMore, new (string, Button, Action)[]
        {
            ("Copiar resultado", _copy, () => _copy.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent))),
            ("Abrir pasta do último script", _openFolder, () => OpenFolder(_lastFolder)),
        });
        AutomationProperties.SetName(_resultMore, "Mais ações do resultado");
        DockPanel.SetDock(resultCopies, Dock.Right);
        resultButtons.Children.Add(resultCopies);
        _ignore.Margin = new Thickness(0);   // acao que esconde o requisito: longe dos botoes de copiar
        resultButtons.Children.Add(_ignore);
        Place(resultGrid, resultButtons, 0, 1);
        _resultTab.Content = Pad(resultGrid);

        // ---- abas Nao aplicados / Aplicados: busca, tabela com etiquetas, detalhe e estado vazio
        foreach (var g in new[] { _pendingGrid, _appliedGrid, _ignGrid }) g.GridLinesVisibility = DataGridGridLinesVisibility.None;   // sem linhas entre os requisitos
        foreach (var (g, last, lastPath) in new[] { (_pendingGrid, "Objetos pendentes", nameof(TrackRow.ObjectsShort)), (_appliedGrid, "Objetos aplicados", nameof(TrackRow.ObjectsShort)) })
        {
            ResumoWindow.AddColumn(g, "Req", nameof(TrackRow.Req), 72);
            g.Columns.Add(PillColumn("Versão", nameof(TrackRow.Version), 170, "PrimarySoftBrush", "PrimaryBrush"));
            g.Columns.Add(PillColumn("Banco modelo", nameof(TrackRow.Database), 190, "NeutralSoftBrush", "TextBrush"));
            g.Columns.Add(new DataGridTextColumn { Header = last, Binding = new Binding(lastPath), Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 200, ElementStyle = ObjectsStyle() });   // a que estica: o resto tem largura fixa
            ResumoWindow.AddColumn(g, "Autor", nameof(TrackRow.Author), 110);
            g.Columns.Add(new DataGridTextColumn { Header = g == _pendingGrid ? "Commit" : "Aplicado em", Binding = new Binding(nameof(TrackRow.DateText)), Width = 120 });
            if (g == _pendingGrid) g.Columns.Add(AgeColumn());
            g.GroupStyle.Add(BuildGroupStyle());
        }
        AutomationProperties.SetName(_pendingGrid, "Requisitos com script ainda não aplicado");
        AutomationProperties.SetName(_appliedGrid, "Requisitos com script já aplicado");
        AutomationProperties.SetName(_pendingSearch, "Buscar nos requisitos não aplicados");
        AutomationProperties.SetName(_appliedSearch, "Buscar nos requisitos aplicados");
        _pendingSearch.TextChanged += (_, _) => ApplyRows(_pendingGrid, _pendingRows, _pendingSearch, _pendingCount, _pendingEmpty, PendingEmptyText, _pendingChips, _pendingFilter);
        _appliedSearch.TextChanged += (_, _) => ApplyRows(_appliedGrid, _appliedRows, _appliedSearch, _appliedCount, _appliedEmpty, AppliedEmptyText, _appliedChips, _appliedFilter);
        _pendingGrid.SelectionChanged += (_, _) => ShowRowDetail(_pendingGrid, _pendingDetailTitle, _pendingDetail, "Pendente");
        _appliedGrid.SelectionChanged += (_, _) => ShowRowDetail(_appliedGrid, _appliedDetailTitle, _appliedDetail, "Aplicado");

        var pendingButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        pendingButtons.Children.Add(_rowExplain);
        pendingButtons.Children.Add(_rowGenerate);
        var appliedButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        appliedButtons.Children.Add(_appExplain);
        _pendingGrid.SelectionMode = DataGridSelectionMode.Extended;   // varias linhas: ignorar em lote
        _me = ConsultaView.LoadPrefs(dataFolder).Me;
        pendingButtons.Children.Add(_pendingMore);
        _rowIgnore.Margin = new Thickness(32, 0, 0, 0);   // esconde o requisito: longe de Gerar
        pendingButtons.Children.Add(_rowIgnore);
        appliedButtons.Children.Add(_appliedMore);
        _pendingMore.Click += (_, _) => ShowCopyMenu(_pendingMore, new (string, Button, Action)[]
        {
            ("Copiar linhas selecionadas", _pendingCopy, () => CopyRows(_pendingGrid)),
            ("Copiar nº dos req", _rowCopyReqs, CopyReqNumbers),
            ("Copiar detalhe", _pendingCopyDetail, () => CopyText(_pendingDetail.Text, "Detalhe copiado.")),
            ("Exportar CSV…", _pendingExport, () => ExportRows(_pendingGrid, "pendentes")),
        });
        _appliedMore.Click += (_, _) => ShowCopyMenu(_appliedMore, new (string, Button, Action)[]
        {
            ("Copiar linhas selecionadas", _appliedCopy, () => CopyRows(_appliedGrid)),
            ("Copiar detalhe", _appliedCopyDetail, () => CopyText(_appliedDetail.Text, "Detalhe copiado.")),
            ("Exportar CSV…", _appliedExport, () => ExportRows(_appliedGrid, "aplicados")),
        });
        AutomationProperties.SetName(_pendingMore, "Copiar e exportar os não aplicados");
        AutomationProperties.SetName(_appliedMore, "Copiar e exportar os aplicados");
        foreach (var gc in new[] { _pendingGroup, _appliedGroup })
        {
            gc.ItemsSource = DdlPlan.GroupModes;
            gc.SelectedIndex = Math.Clamp(s_groupMode, 0, DdlPlan.GroupModes.Length - 1);
            gc.SelectionChanged += (s, _) =>
            {
                if (_syncGroup) return;
                _syncGroup = true;
                s_groupMode = Math.Max(0, ((ComboBox)s!).SelectedIndex);
                _pendingGroup.SelectedIndex = _appliedGroup.SelectedIndex = s_groupMode;
                _syncGroup = false;
                ReapplyRows();
            };
            AutomationProperties.SetName(gc, "Agrupar a tabela por");
        }
        _rowCopyReqs.Click += (_, _) => CopyReqNumbers();
        _pendingCopyDetail.Click += (_, _) => CopyText(_pendingDetail.Text, "Detalhe copiado.");
        _appliedCopyDetail.Click += (_, _) => CopyText(_appliedDetail.Text, "Detalhe copiado.");
        _copyShort.Click += (_, _) => CopyShortSummary();
        _oldestBtn.Click += (_, _) => ShowOldest();
        AutomationProperties.SetName(_rowCopyReqs, "Copiar os números dos requisitos selecionados");
        AutomationProperties.SetName(_copyShort, "Copiar resumo curto do resultado");
        _pendingTab.Content = Pad(TrackingPage(_pendingSearch, _pendingCount, _pendingGrid, _pendingEmpty, _pendingDetailTitle, pendingButtons, _pendingDetail, _pendingChips, [_pendingGroup], _pendingClear, "Req, versão, banco ou objeto"));
        _appliedTab.Content = Pad(TrackingPage(_appliedSearch, _appliedCount, _appliedGrid, _appliedEmpty, _appliedDetailTitle, appliedButtons, _appliedDetail, _appliedChips, [_appliedGroup], _appliedClear, "Req, versão, banco ou objeto"));

        // ---- aba Ignorados
        _ignGrid.SelectionMode = DataGridSelectionMode.Extended;
        ResumoWindow.AddColumn(_ignGrid, "Req", nameof(IgnRow.Req), 90);
        ResumoWindow.AddColumn(_ignGrid, "Pasta de versão", nameof(IgnRow.FolderText), 200);
        _ignGrid.Columns.Add(new DataGridTextColumn { Header = "Motivo", Binding = new Binding(nameof(IgnRow.Note)), Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 160,
            ElementStyle = ObjectsStyleFor(nameof(IgnRow.Note)) });
        ResumoWindow.AddColumn(_ignGrid, "Desde", nameof(IgnRow.DateText), 110);
        AutomationProperties.SetName(_ignGrid, "Requisitos ignorados");
        AutomationProperties.SetName(_ignSearch, "Buscar nos requisitos ignorados");
        _ignSearch.Width = 320;
        _ignCount.VerticalAlignment = VerticalAlignment.Center;
        _ignCount.Margin = new Thickness(12, 0, 0, 0);
        _ignCount.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var ignBar = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = false };
        ignBar.Children.Add(WithHint(_ignSearch, "Req, pasta ou motivo"));
        _ignClear.Click += (_, _) => _ignSearch.Clear();
        _pendingClear.Click += (_, _) => ClearRowFilters(_pendingSearch, _pendingFilter);
        _appliedClear.Click += (_, _) => ClearRowFilters(_appliedSearch, _appliedFilter);
        ignBar.Children.Add(_ignCount);
        var ignGrid = new Grid();
        ignGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        ignGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        ignGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var ignArea = new Grid();
        ignArea.Children.Add(_ignGrid);
        _ignoredEmpty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _ignoredEmpty.Text = "Nenhum requisito ignorado.\nQuando você ignorar um requisito, ele aparece aqui e dá para voltar a conferir.";
        ignArea.Children.Add(EmptyWithClear(_ignoredEmpty, _ignClear));
        Place(ignGrid, ignBar, 0, 0);
        Place(ignGrid, ignArea, 0, 1);
        Place(ignGrid, _remove, 0, 2);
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
        var formCard = Card(form, new Thickness(0, 0, 0, 8));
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
        footerButtons.Children.Add(_help);
        footerButtons.Children.Add(_refresh);
        footerButtons.Children.Add(close);
        Grid.SetColumn(footerButtons, 1);
        footer.Children.Add(statusRow);
        footer.Children.Add(footerButtons);

        var root = new Grid { Margin = new Thickness(24, 20, 24, 20) };
        for (var i = 0; i < 6; i++)
            root.RowDefinitions.Add(new RowDefinition { Height = i == 4 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        // a frase-resumo e o botao dos mais antigos numa linha so; as contagens ficam no titulo das abas
        var cardsRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10), LastChildFill = true };
        _headline.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        _headline.VerticalAlignment = VerticalAlignment.Center;
        _oldestBtn.Margin = new Thickness(12, 0, 0, 0);
        _oldestBtn.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(_oldestBtn, Dock.Right);
        cardsRow.Children.Add(_oldestBtn);
        cardsRow.Children.Add(_headline);
        Grid.SetRow(header, 0); Grid.SetRow(formCard, 1); Grid.SetRow(cardsRow, 2); Grid.SetRow(feedback, 3); Grid.SetRow(tabsCard, 4); Grid.SetRow(footer, 5);
        root.Children.Add(header); root.Children.Add(formCard); root.Children.Add(cardsRow); root.Children.Add(feedback); root.Children.Add(tabsCard); root.Children.Add(footer);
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
        _ignGrid.SelectionChanged += (_, _) => _remove.IsEnabled = _ignGrid.SelectedItems.Count > 0 && !_busy;
        _ignSearch.TextChanged += (_, _) => ApplyIgnored();
        _help.Click += (_, _) => ShowHelp();
        _clock.Tick += (_, _) => { if (_busy && _status.Text.StartsWith(_runText, StringComparison.Ordinal)) _status.Text = $"{_runText} {(int)(DateTime.Now - _runStart).TotalSeconds} s"; };
        _cancel.ToolTip = "Cancela a operação. Nada é alterado.";
        _pendingCopy.Click += (_, _) => CopyRows(_pendingGrid);
        _appliedCopy.Click += (_, _) => CopyRows(_appliedGrid);
        _pendingExport.Click += (_, _) => ExportRows(_pendingGrid, "pendentes");
        _appliedExport.Click += (_, _) => ExportRows(_appliedGrid, "aplicados");
        _req.TextChanged += (_, _) => { _reqClear.Visibility = _req.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; if (_reqError.Visibility == Visibility.Visible && DdlView.ReqError(_req.Text) is null) CleanReq(); if (_reqError.Visibility != Visibility.Visible) _reqHint.Visibility = _req.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; };
        _req.LostFocus += (_, _) => CleanReq();
        _reqClear.Click += (_, _) => { _req.Clear(); _req.Focus(); };
        DataObject.AddPastingHandler(_req, (_, e) =>
        {
            if (e.DataObject.GetData(DataFormats.UnicodeText) is string pasted && DdlView.TryParseReq(pasted, out var pastedReq))
            {
                e.CancelCommand();
                _req.Text = pastedReq.ToString();
                _req.CaretIndex = _req.Text.Length;
            }
        });
        _appExplain.Click += async (_, _) => { if (_appliedGrid.SelectedItem is TrackRow row) await ExplainReqAsync(row.Req); };
        _refresh.Click += async (_, _) => await RefreshTrackingAsync();
        _ignGrid.KeyDown += async (_, e) => { if (e.Key == Key.Delete) { e.Handled = true; await UnignoreAsync(); } };
        _pendingGrid.MouseDoubleClick += async (_, _) => { if (_pendingGrid.SelectedItem is TrackRow row) await ExplainReqAsync(row.Req); };
        _appliedGrid.MouseDoubleClick += async (_, _) => { if (_appliedGrid.SelectedItem is TrackRow row) await ExplainReqAsync(row.Req); };
        _rowExplain.Click += async (_, _) => { if (_pendingGrid.SelectedItem is TrackRow row) await ExplainReqAsync(row.Req); };
        _rowGenerate.Click += async (_, _) =>
        {
            var reqs = _pendingGrid.SelectedItems.Cast<TrackRow>().Select(r => r.Req).Distinct().OrderBy(r => r).ToList();
            if (reqs.Count == 1) { _req.Text = reqs[0].ToString(); await GenerateAsync(all: false); }
            else if (reqs.Count > 1) await GenerateManyAsync(reqs);
        };
        _rowIgnore.Click += async (_, _) => await IgnoreRowsAsync(_pendingGrid.SelectedItems.Cast<TrackRow>().ToList());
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
                var box = _tabs.SelectedItem == _appliedTab ? _appliedSearch : _tabs.SelectedItem == _pendingTab ? _pendingSearch : _tabs.SelectedItem == _ignoredTab ? _ignSearch : null;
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
        AutomationProperties.SetName(_help, "Ajuda: abas e atalhos");
        AutomationProperties.SetName(_reqClear, "Limpar o número do requisito");
        AutomationProperties.SetName(_pendingCopy, "Copiar as linhas selecionadas dos não aplicados");
        AutomationProperties.SetName(_appliedCopy, "Copiar as linhas selecionadas dos aplicados");
        AutomationProperties.SetName(_pendingExport, "Exportar os não aplicados em CSV");
        AutomationProperties.SetName(_appliedExport, "Exportar os aplicados em CSV");
        AutomationProperties.SetName(_output, "Resultado da análise");

        Loaded += async (_, _) =>
        {
            _tabs.SelectedIndex = Math.Clamp(s_lastTab, 0, _tabs.Items.Count - 1);
            _req.Focus();
            await RefreshTrackingAsync();
            SetStatus("Digite o número do requisito e tecle Enter. Só lê: não grava nada e não altera bancos.");
        };
        Closing += (_, _) => { s_lastTab = _tabs.SelectedIndex; if (ActualWidth > 0) s_lastSize = new Size(ActualWidth, ActualHeight); };
        Closed += (_, _) => { _cts?.Cancel(); _bannerTimer.Stop(); _clock.Stop(); };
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
        if (DdlView.TryParseReq(_req.Text, out req)) return true;
        _reqError.Text = "Informe só o número do requisito (ex.: 12345).";
        _reqError.Visibility = Visibility.Visible;
        _reqHint.Visibility = Visibility.Collapsed;
        ShowBanner("Informe o número do requisito (só dígitos).", Kind.Warning, hideAfterSeconds: 6);
        _req.Focus();
        return false;
    }

    /// <summary>Ao sair do campo: "Req 12345" vira 12345; texto invalido mostra o erro ali mesmo (sem bloquear nada).</summary>
    private void CleanReq()
    {
        if (DdlView.TryParseReq(_req.Text, out var r) && _req.Text != r.ToString()) _req.Text = r.ToString();
        var error = DdlView.ReqError(_req.Text);
        _reqError.Text = error ?? "";
        _reqError.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        _reqHint.Visibility = error is null && _req.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Chip de filtro ligado: fundo suave, borda e \u2713, sem o estilo do botao de acao.</summary>
    private static void MarkOn(Button b)
    {
        b.SetResourceReference(Control.BackgroundProperty, "PrimarySoftBrush");
        b.SetResourceReference(Control.BorderBrushProperty, "PrimaryBrush");
        b.FontWeight = FontWeights.SemiBold;
        if (b.Content is string s) b.Content = "\u2713 " + s;
    }

    private void ShowCopyMenu(Button anchor, IEnumerable<(string Header, Button State, Action Run)> items)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (header, state, run) in items)
        {
            var item = new MenuItem { Header = header, IsEnabled = state.IsEnabled, ToolTip = state.ToolTip };
            ToolTipService.SetShowOnDisabled(item, true);
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void RefreshRecent()
    {
        _recent.Children.Clear();
        foreach (var req in _history.Take(5))
        {
            var q = req;
            var chip = new Button { Content = q.ToString(), Height = 28, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 4), ToolTip = $"Preencher com o req {q}" };
            AutomationProperties.SetName(chip, $"Requisito recente {q}");
            chip.Click += (_, _) => { _req.Text = q.ToString(); _req.Focus(); _req.CaretIndex = _req.Text.Length; };
            _recent.Children.Add(chip);
        }
        _recentBox.Visibility = _history.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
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
        _runText = status;
        _runStart = DateTime.Now;
        _clock.Start();
        try
        {
            await work(ct);
            // fecha o status com a hora e a duracao da conferencia
            var took = (int)(DateTime.Now - _runStart).TotalSeconds;
            if (!_status.Text.StartsWith(status, StringComparison.Ordinal))
                _status.Text = _status.Text.TrimEnd() + $"  ·  conferido às {DateTime.Now:HH:mm} em {took} s";
        }
        catch (OperationCanceledException) { ShowBanner("Operação cancelada.", Kind.Info, hideAfterSeconds: 6); SetStatus("Cancelado."); }
        catch (Exception ex)
        {
            AppLog.Warn("Conferencia de DDL falhou.", ex);
            ShowBanner("Não foi possível concluir: " + ex.Message, Kind.Error);
            SetStatus("Não foi possível concluir.");
        }
        finally { _clock.Stop(); SetBusy(false); }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _cancel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        foreach (var b in new Control[] { _explain, _genBtn, _ignore, _refresh }) b.IsEnabled = !busy;
        UpdatePendingButtons();
        _appExplain.IsEnabled = _appliedGrid.SelectedItem is TrackRow && !busy;
        _remove.IsEnabled = _ignGrid.SelectedItems.Count > 0 && !busy;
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
        RefreshRecent();
        await RunAsync("Consultando SVN, Diário e MySQL…", async ct =>
        {
            var (text, summary) = await DdlWatch.ExplainWithSummaryAsync(_settings, _dataFolder, req, ct);
            _output.Text = text;
            _tabs.SelectedItem = _resultTab;
            _genCard.Visibility = Visibility.Collapsed;
            _resultHint.Visibility = Visibility.Collapsed;
            _fullText.Visibility = Visibility.Visible;
            _fullText.IsExpanded = summary is null;   // sem resumo estruturado: o texto e a resposta
            ShowSummary(req, summary);
            _lastSummary = summary;
            _lastReq = req;
            _copyShort.IsEnabled = summary is not null;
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
        _lastStatusText = text;
        var chipText = new TextBlock { Text = $"Req {req}: {text}", FontWeight = FontWeights.SemiBold, FontSize = 12.5 };
        chipText.SetResourceReference(TextBlock.ForegroundProperty, fore);
        chip.Child = chipText;
        AutomationProperties.SetName(chip, $"Req {req}: {text}");
        _summary.Children.Add(chip);

        foreach (var f in s.Folders) _summary.Children.Add(FolderCard(req, f));
        if (NextStep(req, s) is { } next) _summary.Children.Add(next);
        _summary.Visibility = Visibility.Visible;
    }

    /// <summary>Uma pasta de versao do requisito: banco, etiquetas com as contagens e os objetos que faltam.</summary>
    private UIElement FolderCard(int req, DdlCore.Analysis.FolderSummary f)
    {
        var box = new StackPanel();
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(new TextBlock { Text = f.Folder, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        if (f.Database is not null)
        {
            var db = Pill(f.Database, "NeutralSoftBrush", "TextBrush");
            db.Margin = new Thickness(10, 0, 0, 0);
            head.Children.Add(db);
        }
        var stateText = DdlPlan.FolderState(f.Pending, f.Applied, f.Manual);
        var (stBg, stFg) = f.Pending > 0 ? ("WarningSoftBrush", "WarningBrush") : f.Manual > 0 ? ("NeutralSoftBrush", "NeutralBrush") : f.Applied > 0 ? ("SuccessSoftBrush", "SuccessBrush") : ("NeutralSoftBrush", "NeutralBrush");
        var statePill = Pill(stateText, stBg, stFg);
        statePill.Margin = new Thickness(10, 0, 0, 0);
        head.Children.Add(statePill);
        box.Children.Add(head);
        var pills = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        void Add(int n, string text, string bg, string fg)
        {
            if (n <= 0) return;
            var p = Pill($"{n} {text}", bg, fg);
            p.Margin = new Thickness(0, 0, 8, 4);
            pills.Children.Add(p);
        }
        Add(f.Pending, f.Pending == 1 ? "pendente" : "pendentes", "WarningSoftBrush", "WarningBrush");
        Add(f.Applied, f.Applied == 1 ? "aplicado" : "aplicados", "SuccessSoftBrush", "SuccessBrush");
        Add(f.Manual, "para conferir à mão", "NeutralSoftBrush", "NeutralBrush");
        if (pills.Children.Count > 0) box.Children.Add(pills);
        if (f.Note is not null)
        {
            var note = new TextBlock { Text = f.Note, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            Muted(note);
            box.Children.Add(note);
        }
        var key = DdlCore.Database.VersionDatabaseMapper.LastSegment(f.Folder);
        var objects = _pendingRows.Where(r => r.Req == req && string.Equals(DdlCore.Database.VersionDatabaseMapper.LastSegment(r.Folder), key, StringComparison.OrdinalIgnoreCase))
            .SelectMany(r => r.ObjectList).Distinct().ToList();
        if (objects.Count > 0)
        {
            var o = new TextBlock { Text = "Objetos pendentes: " + string.Join(", ", objects), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), FontFamily = new System.Windows.Media.FontFamily("Consolas") };
            box.Children.Add(o);
        }
        var card = Card(box, new Thickness(0, 8, 0, 0));
        card.Padding = new Thickness(12, 10, 12, 10);
        AutomationProperties.SetName(card, $"Pasta {f.Folder}: {f.Pending} pendente(s), {f.Applied} aplicado(s), {f.Manual} para conferir à mão");
        return card;
    }

    /// <summary>O que fazer agora, conforme a situacao do requisito.</summary>
    private UIElement? NextStep(int req, DdlCore.Analysis.ReqSummary s)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        Button Go(string text, Action act, bool primary = false)
        {
            var b = new Button { Content = text, Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0) };
            if (primary) b.SetResourceReference(StyleProperty, "PrimaryButton");
            b.Click += (_, _) => act();
            return b;
        }
        switch (s.Status)
        {
            case DdlCore.Analysis.ReqStatus.Pending:
                row.Children.Add(Go("Gerar script deste requisito", async () => await GenerateAsync(all: false), primary: true));
                break;
            case DdlCore.Analysis.ReqStatus.Applied:
                row.Children.Add(Go("Ver em Aplicados", () => { _appliedSearch.Text = req.ToString(); _tabs.SelectedItem = _appliedTab; }));
                break;
            case DdlCore.Analysis.ReqStatus.Ignored:
                row.Children.Add(Go("Ir para Ignorados", () => { _ignSearch.Text = req.ToString(); _tabs.SelectedItem = _ignoredTab; }));
                break;
            case DdlCore.Analysis.ReqStatus.ManualOnly:
                var t = new TextBlock { Text = "Nada a gerar: confira à mão, no Workbench, os itens marcados “para conferir à mão”.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
                Muted(t);
                return t;
            default:
                return null;
        }
        return row;
    }

    // ------------------------------------------------------------ gerar script

    private async Task GenerateAsync(bool all)
    {
        var req = 0;
        if (!all && !TryReq(out req)) return;
        var started = DateTime.Now;
        await RunAsync(all ? "Conferindo todos os requisitos pendentes e gerando o script…" : "Conferindo o requisito e gerando o script…", async ct =>
        {
            var (message, folder) = all
                ? await DdlWatch.GenerateAllPendingAsync(_settings, _dataFolder, ct)
                : await DdlWatch.GenerateScriptAsync(_settings, _dataFolder, req, ct);
            _output.Text = message;
            _summary.Visibility = Visibility.Collapsed;
            _resultHint.Visibility = Visibility.Collapsed;
            _fullText.Visibility = Visibility.Visible;
            _fullText.IsExpanded = folder is null;
            _tabs.SelectedItem = _resultTab;
            _lastFolder = folder;
            _openFolder.IsEnabled = folder is not null;
            if (folder is null) { _genCard.Visibility = Visibility.Collapsed; ShowBanner("Nada a gerar. Veja o motivo no resultado.", Kind.Info, hideAfterSeconds: 10); SetStatus("Nada a gerar."); return; }
            ShowGenerated(folder, started);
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

    /// <summary>Ignora as linhas escolhidas (cada uma so na sua pasta de versao). Uma linha usa o dialogo completo; varias, so o motivo.</summary>
    private async Task IgnoreRowsAsync(List<TrackRow> rows)
    {
        if (rows.Count == 0) return;
        if (rows.Count == 1) { await IgnoreAsync(rows[0].Req, rows[0].Folder); return; }
        var note = IgnoreDialog.AskBatch(this, rows.Count);
        if (note is null) return;
        try
        {
            var undo = new List<(int Req, string? Folder, List<DdlCore.State.WatchItem> Removed)>();
            foreach (var row in rows)
            {
                var folder = DdlCore.State.MonitorState.FolderKey(row.Folder);
                var removed = await DdlWatch.IgnoreAsync(_dataFolder, row.Req, folder, note, CancellationToken.None);
                undo.Add((row.Req, folder, removed));
            }
            AppLog.Info($"DDL: {rows.Count} requisito(s) ignorado(s) em lote: {string.Join(", ", rows.Select(r => r.Req))}.");
            ShowBanner($"{rows.Count} requisito(s) ignorado(s). Não serão mais conferidos nem avisados.", Kind.Success, "Desfazer", async () =>
            {
                foreach (var u in undo) await DdlWatch.UnignoreAsync(_dataFolder, u.Req, u.Folder, CancellationToken.None, u.Removed);
                ShowBanner($"{undo.Count} requisito(s) voltaram a ser conferidos.", Kind.Info, hideAfterSeconds: 6);
                await RefreshTrackingAsync();
            }, hideAfterSeconds: 15);
            await RefreshTrackingAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn("Ignorar em lote falhou.", ex);
            ShowBanner("Não foi possível ignorar: " + ex.Message, Kind.Error);
            await RefreshTrackingAsync();
        }
    }

    private async Task UnignoreAsync()
    {
        var chosen = _ignGrid.SelectedItems.Cast<IgnRow>().Select(r => r.Rule).ToList();
        if (chosen.Count == 0) return;
        try
        {
            foreach (var r in chosen) await DdlWatch.UnignoreAsync(_dataFolder, r.Req, r.Folder, CancellationToken.None);
            var text = chosen.Count == 1 ? $"Req {chosen[0].Req} volta a ser conferido na próxima varredura."
                                         : $"{chosen.Count} requisitos voltam a ser conferidos na próxima varredura.";
            ShowBanner(text, Kind.Success, "Desfazer", async () =>
            {
                foreach (var r in chosen) await DdlWatch.IgnoreAsync(_dataFolder, r.Req, r.Folder, r.Note, CancellationToken.None);
                ShowBanner("Voltou a ignorar.", Kind.Info, hideAfterSeconds: 6);
                await RefreshTrackingAsync();
            }, hideAfterSeconds: 10);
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
                w.PendingObjects.ToList(), w.Author, SvnCommitRow.When(w.Date.LocalDateTime, DateTime.Today), w.Folder, w.Date.LocalDateTime)).OrderBy(r => r.When).ToList();
            _appliedRows = t.Applied.Select(a => new TrackRow(a.Req, DdlCore.Database.VersionDatabaseMapper.LastSegment(a.Folder), a.Database,
                a.Objects.ToList(), a.Author, SvnCommitRow.When(a.AppliedAt.LocalDateTime, DateTime.Today), a.Folder, a.AppliedAt.LocalDateTime)).OrderByDescending(r => r.When).ToList();
            ApplyRows(_pendingGrid, _pendingRows, _pendingSearch, _pendingCount, _pendingEmpty, PendingEmptyText, _pendingChips, _pendingFilter);
            ApplyRows(_appliedGrid, _appliedRows, _appliedSearch, _appliedCount, _appliedEmpty, AppliedEmptyText, _appliedChips, _appliedFilter);
            SetTabHeader(_pendingTab, $"Não aplicados ({t.Pending.Count})", alert: t.Pending.Count > 0);
            SetTabHeader(_appliedTab, $"Aplicados ({t.Applied.Count})");
            SetTabHeader(_ignoredTab, $"Ignorados ({_rules.Count})");
            ApplyIgnored();
            _updated.Text = "· atualizado às " + DateTime.Now.ToString("HH:mm");
            UpdateHeadline();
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
        text.SetValue(TextBlock.FontSizeProperty, 12.5);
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
    private static Grid TrackingPage(TextBox search, TextBlock count, DataGrid grid, TextBlock empty, TextBlock detailTitle, StackPanel buttons, TextBox detail,
        WrapPanel chips, IEnumerable<FrameworkElement> barButtons, Button clear, string hint)
    {
        count.VerticalAlignment = VerticalAlignment.Center;
        count.Margin = new Thickness(12, 0, 0, 0);
        count.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        empty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = false };
        search.Width = 320;
        bar.Children.Add(WithHint(search, hint));
        bar.Children.Add(count);
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var b in barButtons) right.Children.Add(b);
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);
        var area = new Grid();
        area.Children.Add(grid);
        area.Children.Add(EmptyWithClear(empty, clear));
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
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star), MinHeight = 90 });
        page.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 110 });
        Grid.SetRow(chips, 1);
        Grid.SetRow(area, 2);
        Grid.SetRow(detailGrid, 3);
        for (var i = 0; i < 3; i++) page.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(0) });
        Grid.SetColumnSpan(bar, 3);
        Grid.SetColumnSpan(chips, 3);
        Grid.SetColumnSpan(area, 3);
        Grid.SetColumnSpan(detailGrid, 3);
        var split = new GridSplitter { Width = 6, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            ResizeDirection = GridResizeDirection.Columns, Cursor = Cursors.SizeWE, Visibility = Visibility.Collapsed, ToolTip = "Arraste para dar mais espaço à tabela ou ao detalhe" };
        split.SetResourceReference(Control.BackgroundProperty, "BorderBrush");
        Grid.SetColumn(split, 1); Grid.SetRow(split, 2); Grid.SetRowSpan(split, 2);
        split.DragCompleted += (_, _) =>
        {
            var total = page.ColumnDefinitions[0].ActualWidth + page.ColumnDefinitions[2].ActualWidth;
            if (total > 0) s_splitRatio = Math.Clamp(page.ColumnDefinitions[2].ActualWidth / total, 0.25, 0.6);
        };
        bool? wideNow = null;
        void LayoutPage()
        {
            var wide = page.ActualWidth >= 1300;
            if (wide == wideNow) return;
            wideNow = wide;
            var c = page.ColumnDefinitions;
            if (wide)
            {
                c[0].Width = new GridLength(1 - s_splitRatio, GridUnitType.Star); c[1].Width = new GridLength(6); c[2].Width = new GridLength(s_splitRatio, GridUnitType.Star);
                Grid.SetRowSpan(area, 2); Grid.SetColumnSpan(area, 1);
                Grid.SetRow(detailGrid, 2); Grid.SetRowSpan(detailGrid, 2); Grid.SetColumn(detailGrid, 2); Grid.SetColumnSpan(detailGrid, 1);
                detailGrid.Margin = new Thickness(0);
                split.Visibility = Visibility.Visible;
            }
            else
            {
                c[0].Width = new GridLength(1, GridUnitType.Star); c[1].Width = new GridLength(0); c[2].Width = new GridLength(0);
                Grid.SetRowSpan(area, 1); Grid.SetColumnSpan(area, 3);
                Grid.SetRow(detailGrid, 3); Grid.SetRowSpan(detailGrid, 1); Grid.SetColumn(detailGrid, 0); Grid.SetColumnSpan(detailGrid, 3);
                detailGrid.Margin = new Thickness(0, 10, 0, 0);
                split.Visibility = Visibility.Collapsed;
            }
        }
        page.SizeChanged += (_, _) => LayoutPage();
        page.Children.Add(bar);
        page.Children.Add(chips);
        page.Children.Add(area);
        page.Children.Add(detailGrid);
        page.Children.Add(split);
        return page;
    }

    /// <summary>Aplica busca e filtro por banco; refaz os botoes de banco com a contagem (pela busca atual).</summary>
    private void ApplyRows(DataGrid grid, List<TrackRow> rows, TextBox search, TextBlock count, TextBlock empty, string emptyText, WrapPanel chips, RowFilter filter)
    {
        var q = search.Text.Trim();
        var spec = DdlPlan.ParseSearch(q);
        var keep = (grid.SelectedItem as TrackRow)?.Req;
        if (filter.Database is { } chosen && !rows.Any(r => r.Database == chosen)) filter.Database = null;
        var byText = rows.Where(r => r.Matches(spec)).ToList();

        chips.Children.Clear();
        var dbs = rows.Select(r => r.Database).Where(d => d.Length > 0).Distinct().OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
        if (dbs.Count > 1)
        {
            void Chip(string label, string? db, int n)
            {
                var b = new Button { Content = $"{label} · {n}", Height = 28, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 4) };
                AutomationProperties.SetName(b, $"Banco {label}, {n} requisito(s)");
                if (filter.Database == db) MarkOn(b);
                b.Click += (_, _) => { filter.Database = db; ApplyRows(grid, rows, search, count, empty, emptyText, chips, filter); };
                chips.Children.Add(b);
            }
            Chip("Todos os bancos", null, byText.Count);
            foreach (var d in dbs) Chip(d, d, byText.Count(r => r.Database == d));
        }
        var pending = grid == _pendingGrid;
        void Quick(string label, bool on, int n, Action<bool> set, string tip)
        {
            var b = new Button { Content = $"{label} · {n}", Height = 28, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 4), ToolTip = tip };
            AutomationProperties.SetName(b, $"{label}, {n} requisito(s)");
            if (on) MarkOn(b);
            b.Click += (_, _) => { set(!on); ApplyRows(grid, rows, search, count, empty, emptyText, chips, filter); };
            chips.Children.Add(b);
        }
        var today = DateTime.Today;
        if (rows.Count > 0)
        {
            if (dbs.Count > 1) { var sep = new Border { Width = 1, Height = 18, Margin = new Thickness(6, 0, 12, 4) }; sep.SetResourceReference(Border.BackgroundProperty, "BorderBrush"); chips.Children.Add(sep); }
            Quick("Hoje", filter.Today, byText.Count(r => r.When.Date == today), v => filter.Today = v, "Só os de hoje");
            Quick("Meus", filter.Mine, _me.Length == 0 ? 0 : byText.Count(r => string.Equals(r.Author, _me, StringComparison.OrdinalIgnoreCase)),
                v => { filter.Mine = v && _me.Length > 0; if (v && _me.Length == 0) SetStatus("Informe seu usuário do SVN na Consulta SVN (atalho Meus commits) para usar este filtro."); },
                _me.Length == 0 ? "Informe seu usuário do SVN na Consulta SVN" : $"Só os de {_me}");
            if (pending) Quick("Atrasados", filter.Late, byText.Count(r => r.Level == 2), v => filter.Late = v, $"Mais de {DdlPlan.LateDays} dias sem aplicar");
            Quick("Sem autor", filter.NoAuthor, byText.Count(r => r.Author.Length == 0), v => filter.NoAuthor = v, "Linhas sem autor");
        }
        chips.Visibility = chips.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var shown = byText.Where(r => (filter.Database is null || r.Database == filter.Database)
            && (!filter.Today || r.When.Date == today)
            && (!filter.Mine || string.Equals(r.Author, _me, StringComparison.OrdinalIgnoreCase))
            && (!filter.Late || r.Level == 2)
            && (!filter.NoAuthor || r.Author.Length == 0)).ToList();
        var view = new System.Windows.Data.ListCollectionView(shown);
        if (DdlPlan.GroupProperty(s_groupMode) is { } gp) view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(gp));
        grid.ItemsSource = view;
        if (keep is { } k) grid.SelectedItem = shown.FirstOrDefault(r => r.Req == k);
        var filtered = q.Length > 0 || filter.Database is not null || filter.Today || filter.Mine || filter.Late || filter.NoAuthor;
        count.Text = DdlView.CountText(shown.Count, rows.Count, filtered);
        empty.Text = rows.Count == 0 ? emptyText : DdlPlan.PendingEmpty(true);
        empty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        (pending ? _pendingClear : _appliedClear).Visibility = shown.Count == 0 && rows.Count > 0 && filtered ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearRowFilters(TextBox search, RowFilter filter)
    {
        filter.Database = null;
        filter.Today = filter.Mine = filter.Late = filter.NoAuthor = false;
        search.Clear();
        ReapplyRows();   // a busca pode ja estar vazia: refaz mesmo assim
    }

    private static Grid WithHint(TextBox box, string text)
    {
        var hint = new TextBlock { Text = text, IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        box.TextChanged += (_, _) => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var host = new Grid();
        host.Children.Add(box);
        host.Children.Add(hint);
        return host;
    }

    private static StackPanel EmptyWithClear(TextBlock empty, Button clear)
    {
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(empty);
        panel.Children.Add(clear);
        return panel;
    }

    private static Button NewClear() => new() { Content = "Limpar filtros", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };

    private void ApplyIgnored()
    {
        var q = _ignSearch.Text.Trim();
        var rows = _rules.Select(r => new IgnRow(r)).Where(r => r.Matches(q)).ToList();
        _ignGrid.ItemsSource = rows;
        _ignCount.Text = DdlView.CountText(rows.Count, _rules.Count, q.Length > 0);
        _ignClear.Visibility = rows.Count == 0 && _rules.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _ignoredEmpty.Text = _rules.Count == 0
            ? "Nenhum requisito ignorado.\nQuando você ignorar um requisito, ele aparece aqui e dá para voltar a conferir."
            : "Nenhum requisito com esse texto.\nApague a busca para ver todos.";
        _ignoredEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _ignGrid.Visibility = rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdatePendingButtons()
    {
        var n = _pendingGrid.SelectedItems.Count;
        _rowExplain.IsEnabled = n == 1 && !_busy;
        _rowGenerate.IsEnabled = n >= 1 && !_busy;
        var reqCount = _pendingGrid.SelectedItems.Cast<TrackRow>().Select(r => r.Req).Distinct().Count();
        _rowGenerate.Content = reqCount > 1 ? $"Gerar scripts ({reqCount})" : "Gerar script deste req";
        _rowCopyReqs.IsEnabled = n >= 1;
        _rowIgnore.IsEnabled = n >= 1 && !_busy;
        _rowIgnore.Content = n > 1 ? $"Ignorar {n}…" : "Ignorar…";
        _pendingCopy.IsEnabled = n >= 1;
    }

    private static string RowText(TrackRow r) => $"Req {r.Req} | {r.Version} | {r.Database} | {r.Objects} | {r.Author} | {r.DateText}";

    private void CopyRows(DataGrid grid)
    {
        var rows = grid.SelectedItems.Cast<TrackRow>().ToList();
        if (rows.Count == 0) return;
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, rows.Select(RowText)));
            SetStatus(rows.Count == 1 ? "Linha copiada." : $"{rows.Count} linhas copiadas.");
        }
        catch (System.Runtime.InteropServices.COMException) { SetStatus("Não foi possível acessar a área de transferência."); }
    }

    /// <summary>Salva em CSV a lista que esta na tela (com filtro e busca). So grava o arquivo escolhido.</summary>
    private void ExportRows(DataGrid grid, string what)
    {
        var rows = (grid.ItemsSource as System.Collections.IEnumerable)?.Cast<TrackRow>().ToList() ?? [];
        if (rows.Count == 0) { ShowBanner("Não há linhas para exportar.", Kind.Warning, hideAfterSeconds: 6); return; }
        var sep = CsvExporter.Separator;
        var sb = new System.Text.StringBuilder();
        sb.Append(string.Join(sep, new[] { "Req", "Versão", "Banco modelo", "Objetos", "Autor", what == "pendentes" ? "Commit" : "Aplicado em" })).Append("\r\n");
        foreach (var r in rows)
            sb.Append(string.Join(sep, new[] { r.Req.ToString(), r.Version, r.Database, r.Objects, r.Author, r.DateText }.Select(CsvExporter.Escape))).Append("\r\n");
        var dlg = new Microsoft.Win32.SaveFileDialog { Title = "Exportar CSV", Filter = "CSV (*.csv)|*.csv", FileName = $"DDL-{what}-{DateTime.Now:yyyyMMdd}.csv", DefaultExt = ".csv", OverwritePrompt = true };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            CsvExporter.Save(dlg.FileName, sb.ToString());
            AppLog.Info($"DDL: lista de {what} exportada em {dlg.FileName} ({rows.Count} linhas).");
            var dir = System.IO.Path.GetDirectoryName(dlg.FileName);
            ShowBanner($"{rows.Count} linha(s) salvas em {dlg.FileName}", Kind.Success, "Abrir pasta", () => OpenFolder(dir), hideAfterSeconds: 15);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowBanner("Não foi possível salvar: " + ex.Message + " Se o arquivo estiver aberto no Excel, feche-o e tente de novo.", Kind.Error);
        }
    }

    // ------------------------------------------------------------ resumo, agrupamento, lote e copias

    private static Style AgeStyle()
    {
        var st = new Style(typeof(TextBlock));
        st.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(nameof(TrackRow.LevelText))));
        void When(int level, string brush)
        {
            var t = new DataTrigger { Binding = new Binding(nameof(TrackRow.Level)), Value = level };
            t.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension(brush)));
            t.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
            st.Triggers.Add(t);
        }
        When(2, "DangerBrush");
        When(1, "WarningBrush");
        return st;
    }

    private static DataGridTextColumn AgeColumn() =>
        new() { Header = "Idade", Binding = new Binding(nameof(TrackRow.AgeText)), Width = 100, SortMemberPath = nameof(TrackRow.When), ElementStyle = AgeStyle() };

    private static GroupStyle BuildGroupStyle()
    {
        var exp = new FrameworkElementFactory(typeof(Expander));
        exp.SetValue(Expander.IsExpandedProperty, true);
        exp.SetValue(Control.FontWeightProperty, FontWeights.SemiBold);
        var mb = new MultiBinding { StringFormat = "{0} — {1} linha(s)" };
        mb.Bindings.Add(new Binding("Name"));
        mb.Bindings.Add(new Binding("ItemCount"));
        exp.SetBinding(Expander.HeaderProperty, mb);
        exp.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
        var style = new Style(typeof(GroupItem));
        style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(GroupItem)) { VisualTree = exp }));
        return new GroupStyle { ContainerStyle = style };
    }

    private void ReapplyRows()
    {
        ApplyRows(_pendingGrid, _pendingRows, _pendingSearch, _pendingCount, _pendingEmpty, PendingEmptyText, _pendingChips, _pendingFilter);
        ApplyRows(_appliedGrid, _appliedRows, _appliedSearch, _appliedCount, _appliedEmpty, AppliedEmptyText, _appliedChips, _appliedFilter);
    }

    private void UpdateHeadline()
    {
        int? oldest = _pendingRows.Count > 0 ? DdlPlan.Days(_pendingRows.Min(r => r.When), DateTime.Now) : null;
        var dbs = _pendingRows.Select(r => r.Database).Where(d => d.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        _headline.Text = DdlPlan.Headline(_pendingRows.Count, _appliedRows.Count, _rules.Count, dbs, oldest, null);
        _oldestBtn.Visibility = _pendingRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowOldest()
    {
        _tabs.SelectedItem = _pendingTab;
        foreach (var c in _pendingGrid.Columns) c.SortDirection = null;
        _pendingFilter.Database = null; _pendingFilter.Today = _pendingFilter.Mine = _pendingFilter.Late = _pendingFilter.NoAuthor = false;
        _pendingSearch.Clear();
        ReapplyRows();
        if (_pendingRows.Count == 0) return;
        var first = _pendingRows.OrderBy(r => r.When).First();
        _pendingGrid.SelectedItem = (_pendingGrid.ItemsSource as System.Collections.IEnumerable)?.Cast<TrackRow>().FirstOrDefault(r => r.Req == first.Req && r.Database == first.Database);
        if (_pendingGrid.SelectedItem is not null) _pendingGrid.ScrollIntoView(_pendingGrid.SelectedItem);
    }

    private void CopyText(string text, string done)
    {
        if (text.Length == 0) return;
        try { Clipboard.SetText(text); SetStatus(done); }
        catch (System.Runtime.InteropServices.COMException) { SetStatus("Não foi possível acessar a área de transferência."); }
    }

    private void CopyReqNumbers()
    {
        var list = DdlPlan.ReqList(_pendingGrid.SelectedItems.Cast<TrackRow>().Select(r => r.Req));
        CopyText(list, list.Length == 0 ? "" : $"Copiado: {list}");
    }

    private void CopyShortSummary()
    {
        if (_lastSummary is not { } s) return;
        CopyText(DdlPlan.ShortSummary(_lastReq, _lastStatusText, s.Folders.Select(f => (f.Folder, f.Database, f.Pending, f.Applied, f.Manual))), "Resumo curto copiado.");
    }

    /// <summary>Gera o arquivo .sql de cada requisito selecionado, um depois do outro. So grava arquivos; nada vai ao banco.</summary>
    private async Task GenerateManyAsync(List<int> reqs)
    {
        var started = DateTime.Now;
        await RunAsync($"Conferindo {reqs.Count} requisitos e gerando os scripts…", async ct =>
        {
            var sb = new System.Text.StringBuilder();
            string? last = null;
            var made = 0;
            foreach (var r in reqs)
            {
                ct.ThrowIfCancellationRequested();
                SetStatus($"Gerando o script do req {r} ({made + 1} de {reqs.Count})…");
                var (message, folder) = await DdlWatch.GenerateScriptAsync(_settings, _dataFolder, r, ct);
                sb.Append("===== Req ").Append(r).Append(" =====\r\n").Append(message).Append("\r\n\r\n");
                if (folder is not null) { last = folder; made++; }
            }
            _output.Text = sb.ToString();
            _summary.Visibility = Visibility.Collapsed;
            _resultHint.Visibility = Visibility.Collapsed;
            _fullText.Visibility = Visibility.Visible;
            _fullText.IsExpanded = last is null;
            _tabs.SelectedItem = _resultTab;
            _lastFolder = last;
            _openFolder.IsEnabled = last is not null;
            _copyShort.IsEnabled = false;
            if (last is null) { _genCard.Visibility = Visibility.Collapsed; ShowBanner("Nada a gerar. Veja o motivo no resultado.", Kind.Info, hideAfterSeconds: 10); SetStatus("Nada a gerar."); return; }
            ShowGenerated(last, started);
            AppLog.Info($"DDL: scripts de {made} de {reqs.Count} requisito(s) gerados (último em {last}).");
            ShowBanner($"{made} de {reqs.Count} script(s) gerado(s). O app só grava os arquivos; revise e rode no Workbench.", Kind.Success, "Abrir pasta", () => OpenFolder(last));
            SetStatus($"{made} script(s) gerado(s).");
        });
    }

    private void ShowRowDetail(DataGrid grid, TextBlock title, TextBox box, string state)
    {
        var selected = grid.SelectedItems.Cast<TrackRow>().ToList();
        if (grid == _pendingGrid) UpdatePendingButtons();
        else { _appExplain.IsEnabled = selected.Count == 1 && !_busy; _appliedCopy.IsEnabled = selected.Count >= 1; }
        if (selected.Count == 0) { title.Text = "Selecione um requisito"; box.Text = ""; return; }
        if (selected.Count > 1)
        {
            title.Text = $"{selected.Count} requisitos selecionados";
            box.Text = string.Join(Environment.NewLine, selected.Select(r => $"Req {r.Req} · {r.Version} · {r.Database}"));
            return;
        }
        var row = selected[0];
        title.Text = $"Req {row.Req} · {row.Version}";
        box.Text = $"Situação:  {state}{Environment.NewLine}Banco:     {row.Database}{Environment.NewLine}Autor:     {row.Author}{Environment.NewLine}" +
                   $"{(state == "Pendente" ? "Commit:    " : "Aplicado:  ")}{row.DateText}{Environment.NewLine}{Environment.NewLine}" +
                   $"Objetos ({row.ObjectList.Count}):{Environment.NewLine}" + string.Join(Environment.NewLine, row.ObjectList.Select(o => "  " + o));
    }

    private static Style ObjectsStyleFor(string path)
    {
        var st = new Style(typeof(TextBlock));
        st.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        st.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(path)));
        return st;
    }

    // ------------------------------------------------------------ resultado da geracao e ajuda

    private static void OpenFile(string path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = path, UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { AppLog.Warn("Nao foi possivel abrir o script.", ex); }
    }

    /// <summary>"Ver script": o .sql na tela, com Copiar script. Mostra no maximo 60 mil caracteres; o arquivo inteiro fica em disco.</summary>
    private UIElement ScriptPreview(ScriptFile f, bool expanded)
    {
        var text = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 13,
            MaxHeight = 280, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(8, 6, 8, 6) };
        text.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        AutomationProperties.SetName(text, "Conteúdo do script " + f.Name);
        var note = new TextBlock { FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        Muted(note);
        var copy = new Button { Content = "Copiar script", Height = 28, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left,
            ToolTip = "Copia o script inteiro (do arquivo), para colar no Workbench" };
        AutomationProperties.SetName(copy, "Copiar o script " + f.Name);
        var body = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        body.Children.Add(text);
        body.Children.Add(note);
        body.Children.Add(copy);
        try
        {
            var (preview, truncated) = DdlView.ReadPreview(f.Path);
            text.Text = preview;
            if (truncated) { note.Text = "Mostrando só o começo do script. O arquivo inteiro está em disco; “Copiar script” copia tudo."; note.Visibility = Visibility.Visible; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            text.Text = "Não foi possível ler o arquivo: " + ex.Message;
            copy.IsEnabled = false;
        }
        copy.Click += (_, _) =>
        {
            try { Clipboard.SetText(File.ReadAllText(f.Path)); copy.Content = "✓ Copiado"; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { copy.Content = "Não foi possível copiar"; }
        };
        var exp = new Expander { Header = $"Ver script: {f.Name}", IsExpanded = expanded, Content = body, Margin = new Thickness(0, 8, 0, 0) };
        AutomationProperties.SetName(exp, "Ver o script " + f.Name);
        return exp;
    }

    /// <summary>Cartao do que a geracao acabou de gravar: pasta, cada .sql (tamanho e comandos) e as acoes.</summary>
    private void ShowGenerated(string folder, DateTime started)
    {
        _genCard.Children.Clear();
        var ok = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8, 12, 8) };
        ok.SetResourceReference(Border.BackgroundProperty, "SuccessSoftBrush");
        var okText = new TextBlock { Text = "Script gerado. O app só grava o arquivo: revise e rode no Workbench. Nenhum banco foi alterado.", TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
        okText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
        ok.Child = okText;
        _genCard.Children.Add(ok);

        var box = new StackPanel();
        var path = new TextBlock { Text = folder, TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
        Muted(path);
        box.Children.Add(FieldLabel("Pasta"));
        box.Children.Add(path);
        var files = DdlView.Inspect(folder, started);
        if (files.Count == 0)
        {
            var none = new TextBlock { Text = "Nenhum .sql novo encontrado na pasta. Veja o texto completo abaixo.", Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
            Muted(none);
            box.Children.Add(none);
        }
        foreach (var f in files)
        {
            var row = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var info = new StackPanel();
            info.Children.Add(new TextBlock { Text = f.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = f.Path });
            var meta = new TextBlock { Text = $"{f.SizeText}  ·  aprox. {f.Commands} comando(s)", FontSize = 12.5 };
            Muted(meta);
            info.Children.Add(meta);
            var acts = new StackPanel { Orientation = Orientation.Horizontal };
            var open = new Button { Content = "Abrir arquivo", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0) };
            var copy = new Button { Content = "Copiar caminho", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(6, 0, 0, 0) };
            var file = f;
            open.Click += (_, _) => OpenFile(file.Path);
            copy.Click += (_, _) => { try { Clipboard.SetText(file.Path); copy.Content = "✓ Copiado"; } catch (System.Runtime.InteropServices.COMException) { copy.Content = "Não foi possível copiar"; } };
            AutomationProperties.SetName(open, "Abrir o arquivo " + f.Name);
            AutomationProperties.SetName(copy, "Copiar o caminho de " + f.Name);
            acts.Children.Add(open);
            acts.Children.Add(copy);
            Grid.SetColumn(acts, 1);
            row.Children.Add(info);
            row.Children.Add(acts);
            box.Children.Add(row);
        }
        // o conteudo dos scripts na propria tela (so leitura do arquivo recem-gravado); com um arquivo so, ja vem aberto
        foreach (var f in files) box.Children.Add(ScriptPreview(f, expanded: files.Count == 1));
        var openFolder = new Button { Content = "Abrir pasta", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 10, 0, 0) };
        openFolder.Click += (_, _) => OpenFolder(folder);
        box.Children.Add(openFolder);
        var card = Card(box, new Thickness(0, 8, 0, 0));
        card.Padding = new Thickness(12, 10, 12, 10);
        _genCard.Children.Add(card);
        _genCard.Visibility = Visibility.Visible;
        _summary.Visibility = Visibility.Collapsed;
    }

    private void ShowHelp()
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 460 };
        void Line(string bold, string rest)
        {
            text.Inlines.Add(new System.Windows.Documents.Run(bold) { FontWeight = FontWeights.SemiBold });
            text.Inlines.Add(new System.Windows.Documents.Run(rest + "\n"));
        }
        Line("Resultado: ", "o que o monitor faz com o requisito, por pasta de versão, e o próximo passo.");
        Line("Não aplicados: ", "scripts que ainda faltam rodar nos bancos modelo. Selecione várias linhas para ignorar em lote.");
        Line("Aplicados: ", "scripts que o monitor já viu aplicados.");
        Line("Ignorados: ", "requisitos que o monitor não confere nem avisa; dá para voltar a conferir.\n");
        Line("Enter / Ctrl+Enter: ", "explica o requisito.");
        Line("F5: ", "atualiza os acompanhamentos.");
        Line("Ctrl+F: ", "busca na aba atual; aceita banco:, autor:, versão:, objeto: e req:.");
        Line("Ctrl+1 a Ctrl+4: ", "troca de aba.");
        Line("Delete (em Ignorados): ", "volta a conferir.\n");
        var note = new System.Windows.Documents.Run("Somente leitura: o app só gera o texto ou o arquivo .sql; nenhum banco é alterado nem executado.") { FontWeight = FontWeights.SemiBold };
        text.Inlines.Add(note);
        var border = new Border { Padding = new Thickness(14), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Child = text };
        border.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var pop = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = _help, Placement = System.Windows.Controls.Primitives.PlacementMode.Top, StaysOpen = false, Child = border, IsOpen = true
        };
        AutomationProperties.SetName(border, "Ajuda da Conferência de DDL");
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

    /// <summary>Ignorar varios de uma vez: cada requisito e ignorado so na pasta de versao em que aparece na lista; so o motivo e comum.</summary>
    public static string? AskBatch(Window owner, int count)
    {
        var dlg = new Window();
        UiKit.StyleDialog(dlg, owner, $"Ignorar {count} requisitos", 520);
        var note = new TextBox { Height = 32, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Motivo (opcional), só para lembrar depois" };
        AutomationProperties.SetName(note, "Motivo");
        var intro = new TextBlock
        {
            Text = $"O monitor deixa de conferir e avisar estes {count} requisitos, cada um só na pasta de versão em que aparece na lista. " +
                   "Só muda o estado do monitor; nenhum banco é alterado. Dá para desfazer logo depois.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        };
        intro.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var ok = new Button { Content = "Ignorar", Width = 100, Height = 34, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        ok.SetResourceReference(StyleProperty, "PrimaryButton");
        var cancel = new Button { Content = "Cancelar", Width = 100, Height = 34, IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(intro);
        panel.Children.Add(UiKit.FieldLabel("Motivo (opcional)"));
        panel.Children.Add(note);
        panel.Children.Add(buttons);
        dlg.Content = panel;
        ok.Click += (_, _) => dlg.DialogResult = true;
        dlg.Loaded += (_, _) => note.Focus();
        return dlg.ShowDialog() == true ? note.Text.Trim() : null;
    }
}
