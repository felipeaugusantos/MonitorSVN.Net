using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using MonitorSVN.Models;
using MonitorSVN.Services;
using static MonitorSVN.LibDialogKit;

namespace MonitorSVN;

/// <summary>
/// Inclui uma lib nova nos modelos escolhidos (pasta-modelo + job-modelo do Jenkins). Sempre mostra o que vai mudar
/// antes de gravar e guarda copia dos originais. O que e gravado, a confirmacao e o backup sao os de sempre; a janela
/// so organiza as escolhas, a previa e o resultado.
/// </summary>
public sealed class IncluirLibWindow : Window
{
    private const int SearchFromModels = 8;

    private readonly AppSettings _settings;
    private readonly TextBox _name = new() { AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, MinHeight = 34, MaxHeight = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top,
        ToolTip = "Uma lib por linha. Dá para colar uma lista (também aceita vírgula ou espaço entre os nomes)." };
    private bool _multi;
    private readonly TextBlock _nameError = new() { FontSize = 13, Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _namePath = new() { FontSize = 13, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly List<Button> _kindButtons = new();
    private readonly TextBlock _kindHint = new() { FontSize = 13, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _source = new();
    private readonly TextBox _output = new();
    private readonly Button _browseSource = new() { Content = "Procurar…", Height = 32, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(6, 0, 0, 0) };
    private readonly Button _browseOutput = new() { Content = "Procurar…", Height = 32, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(6, 0, 0, 0) };
    private readonly TextBlock _lockHint = new() { FontSize = 13, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap };

    private readonly CheckBox _jenkins = new() { IsChecked = true, Margin = new Thickness(0, 12, 0, 0) };
    private readonly CheckBox _days = new() { Margin = new Thickness(0, 10, 0, 0) };
    private readonly Dictionary<string, Button> _chips = new();
    private readonly HashSet<string> _chosen = new();
    private readonly TextBlock _chosenCount = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _search = new() { Width = 200, Height = 28, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    private StackPanel _pathsDetail = new();
    private readonly Button _pathsToggle = new() { Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
    private bool _pathsOpen;

    private readonly StackPanel _summaryPanel = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
    private readonly ListBox _planList = new() { Visibility = Visibility.Collapsed, MinWidth = 270, MaxWidth = 340, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBlock _skippedText = new() { FontSize = 13, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly TextBox _detail = new()
    {
        IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
        VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(8, 6, 8, 6),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, AcceptsReturn = true,
        FontFamily = new FontFamily("Consolas"), FontSize = 13
    };
    private readonly Button _copyPreview = new() { Content = "Copiar prévia", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };

    private readonly RichTextBox _diffBox = NewDiffBox();
    private readonly CheckBox _onlyChanged = new() { Content = "Só os que mudam", Margin = new Thickness(0, 0, 0, 6), IsChecked = false, Visibility = Visibility.Collapsed };
    private readonly Dictionary<TemplatePlan, PlanDiff> _diffs = new();
    private readonly Dictionary<string, HashSet<string>> _libsByTemplate = new(StringComparer.OrdinalIgnoreCase);
    private bool _libsLoaded;
    private ChipView _chipView = new();
    private readonly TextBlock _nameInfo = new() { FontSize = 13, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly Button _markGap = new() { Content = "Marcar onde falta", Height = 28, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 0),
        ToolTip = "Marca os modelos que ainda não têm a lib (lê as pastas dos modelos)" };
    private readonly TextBlock _check = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _keys = new() { FontSize = 13, Text = "F5 visualiza · Ctrl+Enter aplica · Ctrl+A marca todos", TextWrapping = TextWrapping.Wrap };
    private Border _sec1 = null!, _sec2 = null!, _sec3 = null!, _sec4 = null!;
    private Action _refreshHistory = () => { };
    private string _lastReport = "";
    private readonly Border _staleBanner;
    private readonly Border _resultBanner;
    private readonly TextBlock _resultText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _resultActions = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };

    private readonly StackPanel _progressPanel = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 12) };
    private readonly ProgressBar _progress = new() { Height = 6, Minimum = 0 };
    private readonly TextBlock _progressText = new() { FontSize = 13, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button _cancel = new() { Content = "Cancelar", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };

    private readonly TextBlock _step = new();
    private readonly Button _previewBtn = new() { Content = "Visualizar (F5)", Width = 130, Height = 34, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _apply = new() { Content = "Aplicar", Width = 100, Height = 34, Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
    private readonly Button _close = new() { Content = "Fechar", Width = 90, Height = 34, IsCancel = true };
    private readonly StackPanel _body = new() { Margin = new Thickness(20, 20, 20, 8) };
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

    private static readonly string[] KindNames = { "Cartões", "Boletos", "Tintas", "Outro" };
    private static readonly string[] KindHints =
    {
        @"Cartões: a DLL é compilada em %WORKSPACE%\libCartoes\<nome>\",
        @"Boletos: a DLL é compilada em %WORKSPACE%\libBoletos\<nome>\",
        @"Tintas: a DLL é compilada em %WORKSPACE%\LibTintas\<nome>\",
        "Outro: informe você mesmo as duas pastas."
    };

    private readonly List<string> _dayVersions;
    private readonly List<string> _daySkipped;
    private readonly List<string> _templates;
    private int _kindIndex;
    private bool _nameTouched;
    private bool _busy;
    private bool _applying;
    private bool _hasPreview;
    private CancellationTokenSource? _cts;
    private string? _backupFolder;
    private List<TemplatePlan> _plans = new();

    /// <summary>True depois que a lib foi gravada (mesmo que a janela seja fechada pelo X): quem abriu recarrega a lista.</summary>
    public bool Applied { get; private set; }

    /// <summary>Preenche o nome da lib ao abrir (so o texto do campo; nada e gravado).</summary>
    public string? InitialName { set { if (!string.IsNullOrWhiteSpace(value)) _name.Text = value.Trim(); } }

    public IncluirLibWindow(Window owner, AppSettings settings, List<string> templates, string? preselected,
        IEnumerable<LogEntry> entries)
    {
        _settings = settings;
        _templates = templates;
        (_dayVersions, _daySkipped) = TemplateLibService.DayVersions(entries, settings, DateTime.Now);
        UiKit.StyleDialog(this, owner, "Incluir lib nos modelos", Math.Min(900, SystemParameters.WorkArea.Width - 40));
        RememberPosition(this);
        MaxHeight = Math.Max(420, SystemParameters.WorkArea.Height - 40);

        _staleBanner = Banner("WarningSoftBrush", "WarningBrush", new TextBlock
        {
            Text = "A prévia está desatualizada: algo mudou depois dela. Visualize de novo (F5) para liberar o Aplicar.",
            TextWrapping = TextWrapping.Wrap
        });
        _resultBanner = Banner("DangerSoftBrush", "DangerBrush", _resultText);
        _resultBanner.Child = null;
        _resultBanner.Child = WrapResult();

        // ---- 1 Lib
        var libBox = new StackPanel();
        libBox.Children.Add(UiKit.FieldLabel("Nome da lib"));
        libBox.Children.Add(_name);
        var nameHint = new TextBlock { Text = "Uma por linha, para incluir várias de uma vez. Também aceita colar uma lista.", FontSize = 13, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
        Muted(nameHint);
        libBox.Children.Add(nameHint);
        Muted(_namePath);
        libBox.Children.Add(_namePath);
        Danger(_nameError);
        libBox.Children.Add(_nameError);
        Muted(_nameInfo);
        libBox.Children.Add(_nameInfo);
        var kindLabel = UiKit.FieldLabel("Tipo");
        kindLabel.Margin = new Thickness(0, 12, 0, 4);
        libBox.Children.Add(kindLabel);
        var kinds = new UniformGrid { Rows = 1 };
        for (var i = 0; i < KindNames.Length; i++)
        {
            var idx = i;
            var b = new Button { Content = new TextBlock { Text = KindNames[i] }, Height = 32, MinHeight = 0, Margin = new Thickness(0, 0, i == KindNames.Length - 1 ? 0 : 6, 0) };
            AutomationProperties.SetName(b, "Tipo " + KindNames[i]);
            b.Click += (_, _) => { SelectKind(idx); RefreshPaths(); Invalidate(); };
            _kindButtons.Add(b);
            kinds.Children.Add(b);
        }
        libBox.Children.Add(kinds);
        Muted(_kindHint);
        libBox.Children.Add(_kindHint);

        // ---- 2 Pastas
        var pathsBox = new StackPanel();
        Muted(_lockHint);
        _lockHint.Margin = new Thickness(0);
        pathsBox.Children.Add(_lockHint);
        pathsBox.Children.Add(_pathsToggle);
        _pathsDetail = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        _pathsDetail.Children.Add(UiKit.FieldLabel("Pasta do projeto"));
        _pathsDetail.Children.Add(PathRow(_source, _browseSource, "Pasta do projeto"));
        var outLabel = UiKit.FieldLabel("Pasta de saída da DLL");
        outLabel.Margin = new Thickness(0, 12, 0, 4);
        _pathsDetail.Children.Add(outLabel);
        _pathsDetail.Children.Add(PathRow(_output, _browseOutput, "Pasta de saída da DLL"));
        pathsBox.Children.Add(_pathsDetail);
        _pathsToggle.Click += (_, _) => { _pathsOpen = !_pathsOpen; ApplyPathsOpen(); };
        AutomationProperties.SetName(_pathsToggle, "Mostrar ou esconder as pastas calculadas");

        // ---- 3 Onde aplicar
        var whereBox = new StackPanel();
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var topLeft = new StackPanel { Orientation = Orientation.Horizontal };
        topLeft.Children.Add(UiKit.FieldLabel("Modelos"));
        Muted(_chosenCount);
        _chosenCount.Margin = new Thickness(10, 0, 0, 0);
        topLeft.Children.Add(_chosenCount);
        var topRight = new StackPanel { Orientation = Orientation.Horizontal };
        if (templates.Count > SearchFromModels)
        {
            AutomationProperties.SetName(_search, "Buscar modelo");
            _search.ToolTip = "Buscar modelo";
            _search.TextChanged += (_, _) => ApplyChipFilter(_chipView, _chips, _search.Text);
            topRight.Children.Add(_search);
        }
        topRight.Children.Add(MarkMenu("Onde falta a lib", "Marca os modelos que ainda não têm esta lib (lê as pastas dos modelos)",
            () => { foreach (var t in VisibleTemplates()) _chosen.Add(t); ChipsChanged(); },
            () => { _chosen.Clear(); ChipsChanged(); },
            MarkWhereMissing));
        Grid.SetColumn(topRight, 1);
        top.Children.Add(topLeft);
        top.Children.Add(topRight);
        whereBox.Children.Add(top);

        _chipView = BuildChips(templates, _chips, _chosen, () => ChipsChanged());
        if (preselected is not null && templates.Contains(preselected)) _chosen.Add(preselected);
        else foreach (var t in templates.Where(LastChosen.Contains)) _chosen.Add(t);
        whereBox.Children.Add(_chipView.Panel);
        if (templates.Count == 0)
        {
            var none0 = new TextBlock { Text = "Nenhum modelo configurado. Cadastre os modelos na tela Modelos.", FontSize = 13 };
            Muted(none0);
            whereBox.Children.Add(none0);
        }

        _days.Content = DescribedOption(
            $"Aplicar também nas versões de hoje já criadas ({_dayVersions.Count})",
            _dayVersions.Count == 0 ? "Nenhuma versão de hoje com pasta e job próprios." : "Cada versão do dia que já tem pasta e job próprios recebe a mesma alteração.");
        _days.ToolTip = _dayVersions.Count == 0 ? "Nenhuma versão de hoje com pasta e job próprios." : string.Join(Environment.NewLine, _dayVersions);
        _days.IsEnabled = _dayVersions.Count > 0;
        _days.Click += (_, _) => Invalidate();
        whereBox.Children.Add(_days);

        var hasJenkins = !string.IsNullOrWhiteSpace(settings.JenkinsUrl);
        _jenkins.Content = DescribedOption("Atualizar também o job-modelo no Jenkins",
            hasJenkins ? "Se a atualização do Jenkins falhar, nenhum arquivo local é alterado."
                       : "Configure a URL do Jenkins em Configurações para poder atualizar o job.");
        if (!hasJenkins) { _jenkins.IsChecked = false; _jenkins.IsEnabled = false; }
        _jenkins.Click += (_, _) => Invalidate();
        whereBox.Children.Add(_jenkins);

        // ---- 4 Conferir
        var checkBox = new StackPanel();
        checkBox.Children.Add(_summaryPanel);
        var checkBar = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        _copyPreview.Margin = new Thickness(0);
        DockPanel.SetDock(_copyPreview, Dock.Right);
        checkBar.Children.Add(_copyPreview);
        _onlyChanged.Margin = new Thickness(0);
        _onlyChanged.VerticalAlignment = VerticalAlignment.Center;
        checkBar.Children.Add(_onlyChanged);
        checkBox.Children.Add(checkBar);
        Muted(_skippedText);
        checkBox.Children.Add(_skippedText);
        var split = new Grid { MinHeight = 270 };
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var right = new Grid();
        right.Children.Add(_detail);
        right.Children.Add(_diffBox);
        Grid.SetColumn(right, 1);
        split.Children.Add(_planList);
        split.Children.Add(right);
        checkBox.Children.Add(split);
        _onlyChanged.Click += (_, _) => RebuildPlanList();
        _detail.TextChanged += (_, _) => { if (_detail.Visibility != Visibility.Visible) { _diffBox.Visibility = Visibility.Collapsed; _detail.Visibility = Visibility.Visible; } };
        _detail.Text = "Clique em Visualizar (F5) para ver o que será alterado. Nada é gravado antes de Aplicar.";
        AutomationProperties.SetName(_detail, "Detalhe do que será alterado");
        AutomationProperties.SetName(_planList, "Destinos da alteração");

        // ---- progresso
        _progressPanel.Children.Add(_progress);
        Muted(_progressText);
        _progressPanel.Children.Add(_progressText);
        _progressPanel.Children.Add(_cancel);
        AutomationProperties.SetLiveSetting(_progressText, AutomationLiveSetting.Polite);

        _body.Children.Add(UiKit.Header("Incluir lib nos modelos", "Escolha a lib e os modelos, confira a prévia e só então grave. Os originais são copiados para a pasta de backups."));
        _body.Children.Add(_resultBanner);
        _body.Children.Add(_staleBanner);
        _sec1 = Section("1", "Lib", libBox);
        _sec2 = Section("2", "Pastas", pathsBox);
        _sec3 = Section("3", "Onde aplicar", whereBox);
        _sec4 = Section("4", "Conferir", checkBox);
        _body.Children.Add(_sec1);
        _body.Children.Add(_sec2);
        _body.Children.Add(_sec3);
        _body.Children.Add(_sec4);
        var (histBox, refreshHist) = HistoryBox();
        _refreshHistory = refreshHist;
        _body.Children.Add(histBox);
        _scroll.Content = _body;

        _apply.SetResourceReference(StyleProperty, "PrimaryButton");
        AutomationProperties.SetName(_previewBtn, "Visualizar o que será alterado");
        AutomationProperties.SetName(_apply, "Aplicar a alteração");
        _apply.ToolTip = "Visualize primeiro: o Aplicar só libera depois de uma prévia sem alterações nos campos.";

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(_previewBtn);
        buttons.Children.Add(_apply);
        buttons.Children.Add(_close);
        Muted(_step);
        Muted(_keys);
        _check.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        AutomationProperties.SetLiveSetting(_check, AutomationLiveSetting.Polite);
        _step.TextWrapping = TextWrapping.Wrap;
        _step.FontSize = 13;
        var stepBox = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        stepBox.Children.Add(_check);
        stepBox.Children.Add(_step);
        _check.ToolTip = _step.ToolTip = "Atalhos: F5 visualiza · Ctrl+Enter aplica · Ctrl+A marca todos os modelos visíveis";
        _previewBtn.ToolTip = "Mostra o que será alterado, sem gravar (F5)";
        var footer = new Grid { Margin = new Thickness(20, 8, 20, 16) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(stepBox);
        Grid.SetColumn(buttons, 1);
        footer.Children.Add(buttons);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var progressHost = new Border { Child = _progressPanel, Margin = new Thickness(20, 0, 20, 0) };
        var lower = new StackPanel();
        lower.Children.Add(progressHost);
        lower.Children.Add(footer);
        Grid.SetRow(_scroll, 0);
        Grid.SetRow(lower, 1);
        root.Children.Add(_scroll);
        root.Children.Add(lower);
        Content = root;

        // ---- eventos
        _name.TextChanged += (_, _) => { RefreshPaths(); if (_nameTouched || _name.Text.Trim().Length > 2) ValidateName(false); UpdateNameInfo(); Invalidate(); };
        _name.LostFocus += (_, _) => { _nameTouched = true; ValidateName(false); };
        _source.TextChanged += (_, _) => Invalidate();
        _output.TextChanged += (_, _) => Invalidate();
        _browseSource.Click += (_, _) => Browse(_source);
        _browseOutput.Click += (_, _) => Browse(_output);
        _planList.SelectionChanged += (_, _) => ShowSelectedPlan();
        _copyPreview.Click += (_, _) => CopyPreview();
        _previewBtn.Click += async (_, _) => await PreviewAsync();
        _apply.Click += async (_, _) => await ApplyAsync();
        _cancel.Click += (_, _) => _cts?.Cancel();
        PreviewKeyDown += OnKey;
        Closing += (_, e) => { if (_applying) e.Cancel = true; else LastChosen = new HashSet<string>(_chosen, StringComparer.OrdinalIgnoreCase); };
        Closed += (_, _) => _cts?.Cancel();

        AutomationProperties.SetName(_name, "Nome da lib");
        SelectKind(0);
        ChipsChanged(invalidate: false);
        RefreshPaths();
        UpdateStep();
        Loaded += (_, _) =>
        {
            if (_name.Text.Trim().Length == 0 || IsCustom && _source.Text.Trim().Length == 0) _name.Focus();
            else _previewBtn.Focus();
            _ = LoadLibsAsync();
        };
    }

    // ------------------------------------------------------------ montagem

    private StackPanel WrapResult()
    {
        var p = new StackPanel();
        p.Children.Add(_resultText);
        p.Children.Add(_resultActions);
        return p;
    }

    private static Grid PathRow(TextBox box, Button browse, string what)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        AutomationProperties.SetName(box, what);
        AutomationProperties.SetName(browse, "Procurar " + what);
        Grid.SetColumn(browse, 1);
        g.Children.Add(box);
        g.Children.Add(browse);
        return g;
    }


    // ------------------------------------------------------------ escolhas

    private bool IsCustom => _kindIndex == 3;

    private void SelectKind(int index)
    {
        _kindIndex = index;
        for (var i = 0; i < _kindButtons.Count; i++)
        {
            MarkChoice(_kindButtons[i], i == index, KindNames[i]);
        }
        _kindHint.Text = KindHints[index];
    }

    /// <summary>Pastas calculadas (tipos prontos) ficam recolhidas; so o tipo "Outro" as mostra para digitar.</summary>
    private void ApplyPathsOpen()
    {
        _pathsDetail.Visibility = IsCustom || _pathsOpen ? Visibility.Visible : Visibility.Collapsed;
        _pathsToggle.Visibility = IsCustom ? Visibility.Collapsed : Visibility.Visible;
        _pathsToggle.Content = _pathsOpen ? "Esconder pastas ▴" : "Ver pastas ▾";
    }

    private void RefreshPaths()
    {
        ApplyPathsOpen();
        _source.IsReadOnly = _output.IsReadOnly = !IsCustom;
        _browseSource.IsEnabled = _browseOutput.IsEnabled = IsCustom;
        _lockHint.Text = IsCustom
            ? "Informe as duas pastas (ou use Procurar…)."
            : "🔒 Pastas calculadas pelo tipo e pelo nome. Escolha “Outro” para informar à mão.";
        var names = Names();
        _namePath.Text = names.Count == 0 ? "Exemplo: libCartoesNovo. Uma lib por linha; use só letras, números e _."
            : names.Count == 1 ? "Nome da lib: " + names[0] : $"{names.Count} libs: {string.Join(", ", names)}";
        if (IsCustom) return;
        if (names.Count > 1) _lockHint.Text = "🔒 Pastas calculadas para cada lib pelo tipo e pelo nome.";
        var typed = names.Count == 1 ? names[0] : "";

        // sem nome ainda, mostra o marcador <nome> em vez de deixar "\\" no meio do caminho
        var name = typed.Length == 0 ? "<nome>" : typed;
        var spec = _kindIndex switch
        {
            0 => LibSpec.Cartoes(name),
            1 => LibSpec.Boletos(name),
            _ => LibSpec.Tintas(name)
        };
        _source.Text = spec.SourceDir;
        _output.Text = spec.OutputDir;
    }

    private void Browse(TextBox target)
    {
        var dlg = new OpenFolderDialog { Title = "Escolher pasta" };
        if (Directory.Exists(target.Text)) dlg.InitialDirectory = target.Text;
        if (dlg.ShowDialog(this) == true) target.Text = dlg.FolderName;
    }

    private IEnumerable<string> VisibleTemplates() =>
        _templates.Where(t => _chips[t].Visibility == Visibility.Visible);

    private async Task LoadLibsAsync()
    {
        try
        {
            var found = await Task.Run(() => _templates.Select(t => (t, libs: TemplateLibService.ListLibs(_settings, t))).ToList());
            foreach (var (t, libs) in found) _libsByTemplate[t] = new HashSet<string>(libs, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        _libsLoaded = true;
        UpdateNameInfo();
    }

    private void UpdateNameInfo()
    {
        var nm = Names();
        var text = _libsLoaded && nm.Count > 0 && nm.All(n => n.Length >= 3) ? LibPlan.MultiNameInfoText(nm, _libsByTemplate, _templates.Count) : "";
        _nameInfo.Text = text;
        _nameInfo.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MarkWhereMissing()
    {
        var names = Names();
        if (!_libsLoaded) { _chosenCount.Text = "Lendo os modelos…"; return; }
        if (names.Count == 0) { _chosenCount.Text = "Informe o nome da lib primeiro."; return; }
        foreach (var t in VisibleTemplates())
            if (_libsByTemplate.TryGetValue(t, out var libs) && names.Any(n => !libs.Contains(n))) _chosen.Add(t); else _chosen.Remove(t);
        ChipsChanged();
    }

    private void ChipsChanged(bool invalidate = true)
    {
        foreach (var (t, chip) in _chips)
        {
            var on = _chosen.Contains(t);
            MarkChoice(chip, on, t);
            AutomationProperties.SetName(chip, (on ? "Modelo selecionado " : "Modelo ") + t);
        }
        _chosenCount.Text = $"{_chosen.Count} de {_templates.Count} selecionado(s)";
        if (invalidate) Invalidate();
    }

    private bool ValidateName(bool focus)
    {
        var names = Names();
        string? error = null;
        if (names.Count == 0) error = "Informe o nome da lib.";
        else if (IsCustom && names.Count > 1) error = "No tipo “Outro”, informe uma lib por vez: as pastas valem só para uma.";
        else
            foreach (var n in names)
            {
                try { LibTemplateEditor.ValidateName(n); }
                catch (LibEditException ex) { error = names.Count > 1 ? $"{n}: {ex.Message}" : ex.Message; break; }
            }
        _nameError.Text = error ?? "";
        _nameError.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        if (error is not null && focus) _name.Focus();
        return error is null;
    }

    // ------------------------------------------------------------ estado

    private void Invalidate()
    {
        if (_busy) return;
        _apply.IsEnabled = false;
        if (_hasPreview)
        {
            _staleBanner.Visibility = Visibility.Visible;
            _planList.Opacity = _detail.Opacity = 0.5;
        }
        UpdateStep();
    }

    private bool NameIsValid()
    {
        var names = Names();
        if (names.Count == 0 || (IsCustom && names.Count > 1)) return false;
        try { foreach (var n in names) LibTemplateEditor.ValidateName(n); return true; }
        catch (LibEditException) { return false; }
    }

    private int TargetCount() => _chosen.Count + (_days.IsChecked == true ? _dayVersions.Count : 0);

    private void UpdateChecklist()
    {
        var items = LibPlan.Checklist(NameIsValid(), IsCustom ? _source.Text.Trim().Length > 0 && _output.Text.Trim().Length > 0 : null, TargetCount(),
            _hasPreview, _staleBanner.Visibility == Visibility.Visible, _plans.Count(p => p.Ok));
        _check.Text = LibPlan.ChecklistText(items);
        if (!_apply.IsEnabled) _apply.ToolTip = LibPlan.WhyDisabled(items, "Aplicar") is { Length: > 0 } why ? why : "Visualize primeiro.";
        SetDone(_sec1, NameIsValid());
        SetDone(_sec2, !IsCustom || (_source.Text.Trim().Length > 0 && _output.Text.Trim().Length > 0));
        SetDone(_sec3, TargetCount() > 0);
        SetDone(_sec4, _hasPreview && _staleBanner.Visibility != Visibility.Visible && _plans.Any(p => p.Ok));
    }

    private void UpdateStep()
    {
        UpdateChecklist();
        _step.Text = _applying ? "Gravando…"
            : Applied && !_hasPreview ? "Lib incluída. Altere os campos para incluir outra."
            : !_hasPreview ? "Passo 1 de 2: visualize o que vai mudar."
            : _apply.IsEnabled ? "Passo 2 de 2: confira e clique em Aplicar."
            : _staleBanner.Visibility == Visibility.Visible ? "Prévia desatualizada: visualize de novo."
            : "Nada a aplicar com esta prévia.";
    }

    private void SetBusy(bool busy, bool cancellable, string text)
    {
        _busy = busy;
        _body.IsEnabled = !busy;
        _previewBtn.IsEnabled = !busy;
        if (busy) _apply.IsEnabled = false;
        _progressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _cancel.Visibility = cancellable ? Visibility.Visible : Visibility.Collapsed;
        _progress.IsIndeterminate = busy;
        _progressText.Text = text;
    }

    private void ShowResult(string text, string kind, string? backup = null)
    {
        var (bg, fg) = kind switch
        {
            "ok" => ("SuccessSoftBrush", "SuccessBrush"),
            "warn" => ("WarningSoftBrush", "WarningBrush"),
            _ => ("DangerSoftBrush", "DangerBrush")
        };
        _resultBanner.SetResourceReference(Border.BackgroundProperty, bg);
        _resultText.SetResourceReference(TextBlock.ForegroundProperty, fg);
        _resultText.Text = text;
        _resultActions.Children.Clear();
        _backupFolder = backup;
        if (backup is not null)
        {
            var open = new Button { Content = "Abrir pasta de backups", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 0) };
            var copy = new Button { Content = "Copiar caminho", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0) };
            open.Click += (_, _) => OpenBackup();
            copy.Click += (_, _) => { try { Clipboard.SetText(backup); copy.Content = "✓ Copiado"; } catch (System.Runtime.InteropServices.COMException) { copy.Content = "Não foi possível copiar"; } };
            _resultActions.Children.Add(open);
            _resultActions.Children.Add(copy);
            var rep = new Button { Content = "Copiar relatório", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0) };
            var how = new Button { Content = "Como restaurar", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0) };
            rep.Click += (_, _) => { try { Clipboard.SetText(_lastReport.Length > 0 ? _lastReport : text); rep.Content = "✓ Copiado"; } catch (System.Runtime.InteropServices.COMException) { rep.Content = "Não foi possível copiar"; } };
            how.Click += (_, _) => MessageBox.Show(this, LibPlan.RestoreText(backup), "Como restaurar os originais", MessageBoxButton.OK, MessageBoxImage.Information);
            _resultActions.Children.Add(rep);
            _resultActions.Children.Add(how);
        }
        _resultActions.Visibility = backup is null ? Visibility.Collapsed : Visibility.Visible;
        _resultBanner.Visibility = Visibility.Visible;
        _scroll.ScrollToTop();
    }

    private void OpenBackup()
    {
        try
        {
            if (_backupFolder is not null && Directory.Exists(_backupFolder))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_backupFolder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            _resultText.Text += "\nNão foi possível abrir a pasta: " + ex.Message;
        }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5 && _previewBtn.IsEnabled && !_busy) { e.Handled = true; _ = PreviewAsync(); }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control && _apply.IsEnabled && !_busy) { e.Handled = true; _ = ApplyAsync(); }
        else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control && !_busy && Keyboard.FocusedElement is not TextBoxBase)
        {
            e.Handled = true;
            foreach (var t in VisibleTemplates()) _chosen.Add(t);
            ChipsChanged();
        }
        else if (e.Key == Key.Escape && _busy && _cancel.Visibility == Visibility.Visible) { e.Handled = true; _cts?.Cancel(); }
        else if (e.Key == Key.Escape && _busy) e.Handled = true;   // gravando: nao fecha
    }

    // ------------------------------------------------------------ previa

    private List<string> Names() => LibPlan.ParseNames(_name.Text);

    private LibSpec SpecFor(string name) => Names().Count == 1 || IsCustom
        ? new(name, _source.Text.Trim(), _output.Text.Trim())
        : _kindIndex switch { 0 => LibSpec.Cartoes(name), 1 => LibSpec.Boletos(name), _ => LibSpec.Tintas(name) };

    private List<string> ChosenTemplates() => _templates.Where(_chosen.Contains).ToList();

    private JenkinsClient? NewJenkins() =>
        _jenkins.IsChecked == true ? new JenkinsClient(_settings.JenkinsUrl, _settings.JenkinsUser, _settings.Password) : null;

    private async Task<List<TemplatePlan>> BuildPlansAsync(Action<int, int, string>? report, CancellationToken ct, IReadOnlyList<string>? only = null)
    {
        var libs = only ?? Names();
        if (libs.Count == 0) throw new LibEditException("Informe o nome da lib.");
        foreach (var n in libs) LibTemplateEditor.ValidateName(n);

        var chosen = ChosenTemplates();
        var versions = _days.IsChecked == true ? _dayVersions : new List<string>();
        if (chosen.Count == 0 && versions.Count == 0)
            throw new LibEditException("Marque pelo menos um modelo (ou as versões de hoje).");

        using var jenkins = NewJenkins();
        var plans = new List<TemplatePlan>();
        var targets = chosen.Concat(versions).ToList();
        var steps = targets.Count * libs.Count;
        var step = 0;
        foreach (var lib in libs)
        {
            var spec = SpecFor(lib);
            foreach (var target in targets)
            {
                ct.ThrowIfCancellationRequested();
                step++;
                report?.Invoke(step, steps, libs.Count > 1 ? $"{target} · {lib}" : target);
                var plan = await TemplateLibService.PlanAsync(target, spec, _settings, jenkins, ct);
                plan.Lib = lib;
                plans.Add(plan);
            }
        }
        return plans;
    }

    private void ShowPlans(List<TemplatePlan> plans)
    {
        _plans = plans;
        _hasPreview = true;
        _staleBanner.Visibility = Visibility.Collapsed;
        _planList.Opacity = _detail.Opacity = 1;

        var ok = plans.Count(p => p.Ok);
        var already = plans.Count(p => p.AlreadyExists);
        var errors = plans.Count(p => p.Error is not null);
        _summaryPanel.Children.Clear();
        AddCount(ok, "serão alterados", "serão alterados", "SuccessSoftBrush", "SuccessBrush");
        AddCount(already, "já tem a lib", "já têm a lib", "NeutralSoftBrush", "NeutralBrush");
        AddCount(errors, "com erro", "com erro", "DangerSoftBrush", "DangerBrush");

        _diffs.Clear();
        _multi = plans.Select(p => p.Lib).Distinct().Count() > 1;
        foreach (var p in plans) _diffs[p] = LibPlan.DiffFor(p);
        _onlyChanged.Visibility = plans.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        RebuildPlanList();
        _planList.Visibility = Visibility.Visible;
        _copyPreview.Visibility = Visibility.Visible;
        _copyPreview.Content = "Copiar prévia";

        var skipped = _days.IsChecked == true ? _daySkipped : new List<string>();
        _skippedText.Text = string.Join(Environment.NewLine, skipped);
        _skippedText.Visibility = skipped.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (plans.Count == 0) _detail.Text = "Nada a mostrar.";
        else _planList.Focus();
        _apply.IsEnabled = ok > 0;
        _apply.ToolTip = ok > 0 ? "Grava a lib nos destinos marcados como “Será alterado”." : "Nenhum destino pode ser alterado: veja os motivos na lista.";
        UpdateStep();
    }

    private void RebuildPlanList()
    {
        _planList.Items.Clear();
        var shown = _onlyChanged.IsChecked == true ? _plans.Where(p => p.Ok).ToList() : _plans;
        foreach (var p in shown)
        {
            var (label, bg, fg) = p.Error is not null ? ("Erro", "DangerSoftBrush", "DangerBrush")
                : p.AlreadyExists ? ("Já tem a lib", "NeutralSoftBrush", "NeutralBrush")
                : ("Será alterado", "SuccessSoftBrush", "SuccessBrush");
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(124) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Pill(label, bg, fg));
            var name = new TextBlock { Text = _multi ? $"{p.Template} · {p.Lib}" : p.Template, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(name, 1);
            row.Children.Add(name);
            if (p.Ok && _diffs.TryGetValue(p, out var d))
            {
                var cnt = new TextBlock { Text = d.CountText, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
                Muted(cnt);
                Grid.SetColumn(cnt, 2);
                row.Children.Add(cnt);
            }
            _planList.Items.Add(new ListBoxItem { Content = row, Tag = p, Padding = new Thickness(6, 4, 6, 4) });
        }
        var bad = _planList.Items.Cast<ListBoxItem>().ToList().FindIndex(i => i.Tag is TemplatePlan { Ok: false });
        _planList.SelectedIndex = _planList.Items.Count == 0 ? -1 : bad >= 0 ? bad : 0;
    }

    private void AddCount(int n, string one, string many, string bg, string fg)
    {
        if (n == 0) return;
        var p = Pill($"{n} {(n == 1 ? one : many)}", bg, fg);
        p.Margin = new Thickness(0, 0, 8, 0);
        _summaryPanel.Children.Add(p);
    }

    private void ShowSelectedPlan()
    {
        if (_planList.SelectedItem is not ListBoxItem { Tag: TemplatePlan p }) return;
        _detail.Text = (_multi ? $"Lib {p.Lib}\n" : "") + p.Summary;
        if (p.Ok && _diffs.TryGetValue(p, out var d))
        {
            FillDiff(_diffBox, d);
            _diffBox.Visibility = Visibility.Visible;
            _detail.Visibility = Visibility.Collapsed;
        }
    }

    private void CopyPreview()
    {
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine + Environment.NewLine, _plans.Select(p => p.Summary)));
            _copyPreview.Content = "✓ Copiado";
        }
        catch (System.Runtime.InteropServices.COMException) { _copyPreview.Content = "Não foi possível copiar"; }
    }

    private void ClearPreview()
    {
        _hasPreview = false;
        _plans = new();
        _planList.Items.Clear();
        _diffs.Clear();
        _onlyChanged.Visibility = Visibility.Collapsed;
        _planList.Visibility = Visibility.Collapsed;
        _copyPreview.Visibility = Visibility.Collapsed;
        _skippedText.Visibility = Visibility.Collapsed;
        _summaryPanel.Children.Clear();
        _staleBanner.Visibility = Visibility.Collapsed;
        _detail.Opacity = 1;
        _detail.Text = "Corrija o que está indicado acima e visualize de novo.";
    }

    private async Task PreviewAsync()
    {
        _resultBanner.Visibility = Visibility.Collapsed;
        _nameTouched = true;
        if (!ValidateName(true)) return;

        _cts = new CancellationTokenSource();
        SetBusy(true, true, "Planejando…");
        try
        {
            var plans = await BuildPlansAsync((i, n, t) =>
            {
                _progress.IsIndeterminate = false;
                _progress.Maximum = n;
                _progress.Value = i - 1;
                _progressText.Text = $"Planejando {i} de {n}: {t}";
            }, _cts.Token);
            SetBusy(false, false, "");
            ShowPlans(plans);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            SetBusy(false, false, "");
            ClearPreview();
            _detail.Text = "Visualização cancelada.";
            UpdateStep();
        }
        catch (LibEditException ex)
        {
            SetBusy(false, false, ""); ClearPreview(); ShowResult(ex.Message, "error");
        }
        catch (HttpRequestException ex)
        {
            SetBusy(false, false, ""); ClearPreview(); ShowResult("Jenkins: " + ex.Message, "error");
        }
        catch (TaskCanceledException)
        {
            SetBusy(false, false, ""); ClearPreview(); ShowResult("Jenkins: tempo esgotado aguardando resposta.", "error");
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException)
        {
            SetBusy(false, false, ""); ClearPreview(); ShowResult("URL do Jenkins inválida: " + ex.Message, "error");
        }
        finally
        {
            if (_busy) SetBusy(false, false, "");
            _cts?.Dispose();
            _cts = null;
            UpdateStep();
        }
    }

    // ------------------------------------------------------------ gravar

    private async Task ApplyAsync()
    {
        _resultBanner.Visibility = Visibility.Collapsed;
        if (!ValidateName(true)) return;

        _applying = true;
        SetBusy(true, false, "Conferindo os arquivos antes de gravar…");
        UpdateStep();
        try
        {
            var plans = await BuildPlansAsync(null, CancellationToken.None);   // recalcula a partir do que esta em disco agora
            var ok = plans.Where(p => p.Ok).ToList();
            if (ok.Count == 0)
            {
                SetBusy(false, false, "");
                ShowPlans(plans);
                ShowResult("Nada a gravar: nenhum destino pode ser alterado agora. Veja os motivos na lista.", "warn");
                return;
            }

            var skipped = plans.Count - ok.Count;
            var names = Names();
            var backupRoot = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MonitorSVN", "backups");
            var question = LibPlan.ConfirmText(string.Join(", ", names), false, ok.Count, skipped, _jenkins.IsChecked == true, _days.IsChecked == true, backupRoot) +
                           (names.Count > 1 ? $"\nSão {names.Count} libs, gravadas uma de cada vez; se uma falhar, as outras continuam." : "");
            if (!MessageDialog.Confirm(this, "Confirmar alteração", question))
            {
                SetBusy(false, false, "");
                ShowPlans(plans);
                return;
            }

            var done = new List<(string Lib, List<string> Targets, string Backup)>();
            var failed = new List<(string Lib, string Error)>();
            foreach (var lib in names)
            {
                SetBusy(true, false, names.Count > 1 ? $"Gravando {lib} ({done.Count + failed.Count + 1} de {names.Count})…" : $"Gravando em {ok.Count} destino(s)…");
                try
                {
                    // relê do disco: o que a lib anterior gravou ja conta
                    var own = (await BuildPlansAsync(null, CancellationToken.None, new[] { lib })).Where(p => p.Ok).ToList();
                    if (own.Count == 0) { failed.Add((lib, "nada a gravar (já existe ou não pode ser alterada)")); continue; }
                    using var jenkins = NewJenkins();
                    var backup = await TemplateLibService.ApplyAsync(own, lib, jenkins, backupRoot, CancellationToken.None);
                    done.Add((lib, own.Select(p => p.Template).ToList(), backup));
                }
                catch (LibEditException ex) { failed.Add((lib, ex.Message)); }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException or ArgumentException)
                {
                    failed.Add((lib, "Jenkins: " + (ex is TaskCanceledException ? "tempo esgotado aguardando resposta" : ex.Message) + " (nenhum arquivo local foi alterado)"));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed.Add((lib, ex.Message + " (alguns arquivos podem ter sido alterados: veja os backups)"));
                }
            }
            SetBusy(false, false, "");
            if (done.Count > 0)
            {
                Applied = true;
                ClearPreview();
                _detail.Text = "Alteração gravada. Para conferir, visualize de novo (a lib deve aparecer como “Já tem a lib”).";
                _close.Content = "Concluir";
                _lastReport = string.Join("\r\n\r\n", done.Select(d => LibPlan.Report(d.Lib, false, d.Targets, d.Backup, DateTime.Now)));
                foreach (var d in done) History.Add(LibPlan.HistoryLine(d.Lib, false, d.Targets.Count, DateTime.Now));
                _refreshHistory();
            }
            var text = LibPlan.ApplySummary(done.Select(d => (d.Lib, d.Targets.Count)).ToList(), failed);
            if (done.Count == 1 && failed.Count == 0) text += "\nCópia dos originais: " + done[0].Backup;
            else if (done.Count > 0) text += "\nCópias dos originais em: " + backupRoot;
            ShowResult(text, failed.Count == 0 ? "ok" : done.Count > 0 ? "warn" : "error", done.Count == 0 ? null : done.Count == 1 ? done[0].Backup : backupRoot);
        }
        catch (LibEditException ex)
        {
            // falha no Jenkins ja explica o que foi (ou nao) restaurado
            SetBusy(false, false, "");
            ShowResult("Não foi possível gravar. " + ex.Message, "error");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException or ArgumentException)
        {
            var reason = ex is TaskCanceledException ? "tempo esgotado aguardando resposta" : ex.Message;
            SetBusy(false, false, "");
            ShowResult("Não foi possível gravar. Jenkins: " + reason + "\nNenhum arquivo local foi alterado.", "error");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetBusy(false, false, "");
            ShowResult("Não foi possível gravar. " + ex.Message +
                "\nAlguns arquivos podem ter sido alterados. Os originais estão na pasta de backups (%APPDATA%\\MonitorSVN\\backups).", "error");
        }
        finally
        {
            _applying = false;
            if (_busy) SetBusy(false, false, "");
            UpdateStep();
        }
    }
}
