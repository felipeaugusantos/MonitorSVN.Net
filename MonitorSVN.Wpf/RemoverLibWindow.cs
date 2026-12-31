using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MonitorSVN.Models;
using MonitorSVN.Services;
using static MonitorSVN.LibDialogKit;

namespace MonitorSVN;

/// <summary>
/// Tira uma lib dos modelos escolhidos (pasta-modelo + job-modelo do Jenkins) e, se marcado, das versoes de hoje.
/// Mostra o que vai mudar antes de gravar e guarda copia dos originais. Nao apaga DLLs nem o projeto da lib.
/// O que e gravado, a confirmacao e o backup sao os de sempre; a janela so organiza as escolhas, a previa e o resultado.
/// </summary>
public sealed class RemoverLibWindow : Window
{
    private const int SearchFromModels = 8;

    private readonly AppSettings _settings;
    private string _lib;
    private TextBlock _nameText = new();
    private readonly ComboBox _libPick = new() { Height = 28, MinWidth = 260, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
    private readonly TextBlock _pickLabel = new() { Text = "Trocar a lib", FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 12, 0, 4), Visibility = Visibility.Collapsed };
    private bool _syncLib;
    private readonly List<string> _templates;
    private readonly Dictionary<string, Button> _chips = new();
    private readonly HashSet<string> _chosen = new();
    private readonly TextBlock _chosenCount = new() { FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _search = new() { Width = 200, Height = 28, VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
    private readonly CheckBox _days = new() { Margin = new Thickness(0, 10, 0, 0) };
    private readonly CheckBox _jenkins = new() { IsChecked = true, Margin = new Thickness(0, 12, 0, 0) };
    private readonly List<string> _dayVersions;
    private readonly List<string> _daySkipped;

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
    private readonly TextBlock _where = new() { FontSize = 13, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly Button _markHas = new() { Content = "Marcar onde existe", Height = 28, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 0),
        ToolTip = "Marca os modelos que têm esta lib (lê as pastas dos modelos)" };
    private readonly TextBlock _check = new() { FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _keys = new() { FontSize = 13, Text = "F5 visualiza · Ctrl+Enter remove · Ctrl+A marca todos", TextWrapping = TextWrapping.Wrap };
    private Border _sec1 = null!, _sec2 = null!, _sec3 = null!;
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
    private readonly Button _apply = new() { Content = "Remover", Width = 100, Height = 34, Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
    private readonly Button _close = new() { Content = "Fechar", Width = 90, Height = 34, IsCancel = true };
    private readonly StackPanel _body = new() { Margin = new Thickness(20, 20, 20, 8) };
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

    private bool _busy;
    private bool _applying;
    private bool _hasPreview;
    private CancellationTokenSource? _cts;
    private string? _backupFolder;
    private List<TemplatePlan> _plans = new();

    /// <summary>True depois que a lib foi removida (mesmo que a janela seja fechada pelo X): quem abriu recarrega a lista.</summary>
    public bool Applied { get; private set; }

    public RemoverLibWindow(Window owner, AppSettings settings, string lib, List<string> templates, string? preselected,
        IEnumerable<LogEntry> entries)
    {
        _settings = settings;
        _lib = lib;
        _templates = templates;
        (_dayVersions, _daySkipped) = TemplateLibService.DayVersions(entries, settings, DateTime.Now);
        UiKit.StyleDialog(this, owner, "Remover lib dos modelos", Math.Min(900, SystemParameters.WorkArea.Width - 40));
        RememberPosition(this);
        MaxHeight = Math.Max(420, SystemParameters.WorkArea.Height - 40);

        _staleBanner = Banner("WarningSoftBrush", "WarningBrush", new TextBlock
        {
            Text = "A prévia está desatualizada: algo mudou depois dela. Visualize de novo (F5) para liberar o Remover.",
            TextWrapping = TextWrapping.Wrap
        });
        _resultBanner = Banner("DangerSoftBrush", "DangerBrush", _resultText);
        _resultBanner.Child = null;
        var resultStack = new StackPanel();
        resultStack.Children.Add(_resultText);
        resultStack.Children.Add(_resultActions);
        _resultBanner.Child = resultStack;

        // ---- 1 Lib a remover
        var libBox = new StackPanel();
        var libRow = new Grid();
        libRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        libRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var libName = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8, 12, 8) };
        libName.SetResourceReference(Border.BackgroundProperty, "DangerSoftBrush");
        var libInner = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = new TextBlock { Text = "\uE74D", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        AutomationProperties.SetName(icon, "Lixeira");
        var nameText = new TextBlock { Text = lib, FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        nameText.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        libInner.Children.Add(icon);
        libInner.Children.Add(nameText);
        libName.Child = libInner;
        _nameText = nameText;
        _pickLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        AutomationProperties.SetName(_libPick, "Trocar a lib a remover");
        AutomationProperties.SetName(libName, "Lib a remover: " + lib);
        var copyName = new Button { Content = "Copiar nome", Height = 32, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(8, 0, 0, 0) };
        copyName.Click += (_, _) =>
        {
            try { Clipboard.SetText(_lib); copyName.Content = "✓ Copiado"; }
            catch (System.Runtime.InteropServices.COMException) { copyName.Content = "Não foi possível copiar"; }
        };
        Grid.SetColumn(copyName, 1);
        libRow.Children.Add(libName);
        libRow.Children.Add(copyName);
        libBox.Children.Add(libRow);
        libBox.Children.Add(_pickLabel);
        libBox.Children.Add(_libPick);
        _libPick.SelectionChanged += (_, _) =>
        {
            if (_syncLib || _libPick.SelectedItem is not string picked || picked == _lib) return;
            _lib = picked;
            _nameText.Text = picked;
            AutomationProperties.SetName(libName, "Lib a remover: " + picked);
            copyName.Content = "Copiar nome";
            UpdateWhere();
            Invalidate();
        };

        var what = new TextBlock { Text = "O que sai:", FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 2) };
        Muted(what);
        libBox.Children.Add(what);
        foreach (var line in new[]
        {
            "Do fechamento: _FechamentoArquivos.bat",
            "Dos comandos de compilação: _ComandosBKP.txt e o job-modelo do Jenkins",
            "O arquivo .cmd da lib"
        })
        {
            var t = new TextBlock { Text = "•  " + line, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 0, 0, 0) };
            libBox.Children.Add(t);
        }
        var safe = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 10, 0, 0) };
        safe.SetResourceReference(Border.BackgroundProperty, "SuccessSoftBrush");
        var safeText = new TextBlock { Text = "Não apaga a DLL nem o projeto no SVN.", FontSize = 13, FontWeight = FontWeights.SemiBold };
        safeText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
        safe.Child = safeText;
        libBox.Children.Add(safe);
        Muted(_where);
        _where.Text = "Lendo os modelos para ver onde a lib está…";
        libBox.Children.Add(_where);

        // ---- 2 Onde remover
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
        topRight.Children.Add(MarkMenu("Onde existe a lib", "Marca os modelos que têm esta lib (lê as pastas dos modelos)",
            () => { foreach (var t in VisibleTemplates()) _chosen.Add(t); ChipsChanged(); },
            () => { _chosen.Clear(); ChipsChanged(); },
            MarkWhereExists));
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
            $"Remover também das versões de hoje já criadas ({_dayVersions.Count})",
            _dayVersions.Count == 0 ? "Nenhuma versão de hoje com pasta e job próprios."
                                    : "Versões já criadas continuam com a lib, a menos que você marque esta opção.");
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

        // ---- 3 Conferir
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
        _detail.Text = "Clique em Visualizar (F5) para ver o que será alterado. Nada é gravado antes de Remover.";
        AutomationProperties.SetName(_detail, "Detalhe do que será alterado");
        AutomationProperties.SetName(_planList, "Destinos da remoção");

        _progressPanel.Children.Add(_progress);
        Muted(_progressText);
        _progressPanel.Children.Add(_progressText);
        _progressPanel.Children.Add(_cancel);
        AutomationProperties.SetLiveSetting(_progressText, AutomationLiveSetting.Polite);

        _body.Children.Add(UiKit.Header("Remover lib dos modelos", "Confira a prévia antes de remover. Os originais (inclusive o .cmd) são copiados para a pasta de backups."));
        _body.Children.Add(_resultBanner);
        _body.Children.Add(_staleBanner);
        _sec1 = Section("1", "Lib a remover", libBox);
        _sec2 = Section("2", "Onde remover", whereBox);
        _sec3 = Section("3", "Conferir", checkBox);
        _body.Children.Add(_sec1);
        _body.Children.Add(_sec2);
        _body.Children.Add(_sec3);
        var (histBox, refreshHist) = HistoryBox();
        _refreshHistory = refreshHist;
        _body.Children.Add(histBox);
        _scroll.Content = _body;

        _apply.SetResourceReference(StyleProperty, "DangerButton");
        AutomationProperties.SetName(_previewBtn, "Visualizar o que será alterado");
        AutomationProperties.SetName(_apply, "Remover a lib");
        _apply.ToolTip = "Visualize primeiro: o Remover só libera depois de uma prévia sem alterações nos campos.";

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
        _check.ToolTip = _step.ToolTip = "Atalhos: F5 visualiza · Ctrl+Enter remove · Ctrl+A marca todos os modelos visíveis";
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
        var lower = new StackPanel();
        lower.Children.Add(new Border { Child = _progressPanel, Margin = new Thickness(20, 0, 20, 0) });
        lower.Children.Add(footer);
        Grid.SetRow(_scroll, 0);
        Grid.SetRow(lower, 1);
        root.Children.Add(_scroll);
        root.Children.Add(lower);
        Content = root;

        _planList.SelectionChanged += (_, _) =>
        {
            if (_planList.SelectedItem is not ListBoxItem { Tag: TemplatePlan p }) return;
            _detail.Text = p.Summary;
            if (p.Ok && _diffs.TryGetValue(p, out var d))
            {
                FillDiff(_diffBox, d);
                _diffBox.Visibility = Visibility.Visible;
                _detail.Visibility = Visibility.Collapsed;
            }
        };
        _copyPreview.Click += (_, _) => CopyPreview();
        _previewBtn.Click += async (_, _) => await PreviewAsync();
        _apply.Click += async (_, _) => await ApplyAsync();
        _cancel.Click += (_, _) => _cts?.Cancel();
        PreviewKeyDown += OnKey;
        Closing += (_, e) => { if (_applying) e.Cancel = true; else LastChosen = new HashSet<string>(_chosen, StringComparer.OrdinalIgnoreCase); };
        Loaded += (_, _) => { _previewBtn.Focus(); _ = LoadLibsAsync(); };
        Closed += (_, _) => _cts?.Cancel();

        ChipsChanged(invalidate: false);
        UpdateStep();
    }

    // ------------------------------------------------------------ escolhas

    private async Task LoadLibsAsync()
    {
        try
        {
            var found = await Task.Run(() => _templates.Select(t => (t, libs: TemplateLibService.ListLibs(_settings, t))).ToList());
            foreach (var (t, libs) in found) _libsByTemplate[t] = new HashSet<string>(libs, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        _libsLoaded = true;
        UpdateWhere();
        // seletor com as libs que existem nos modelos (a atual entra mesmo que nao apareca em nenhum)
        var all = _libsByTemplate.Values.SelectMany(s => s).Append(_lib).Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
        if (all.Count > 1)
        {
            _syncLib = true;
            _libPick.ItemsSource = all;
            _libPick.SelectedItem = _lib;
            _syncLib = false;
            _libPick.Visibility = _pickLabel.Visibility = Visibility.Visible;
        }
    }

    private void UpdateWhere()
    {
        var n = _libsByTemplate.Count(kv => kv.Value.Contains(_lib));
        _where.Text = !_libsLoaded ? "Lendo os modelos para ver onde a lib está…"
            : n == 0 ? "A lib não foi encontrada em nenhum dos modelos configurados."
            : $"Está em {n:N0} de {_templates.Count:N0} modelo(s). Use Marcar ▾ → Onde existe a lib para escolher só esses.";
    }

    private void MarkWhereExists()
    {
        if (!_libsLoaded) { _chosenCount.Text = "Lendo os modelos…"; return; }
        foreach (var t in VisibleTemplates())
            if (_libsByTemplate.TryGetValue(t, out var libs) && libs.Contains(_lib)) _chosen.Add(t); else _chosen.Remove(t);
        ChipsChanged();
    }

    private IEnumerable<string> VisibleTemplates() =>
        _templates.Where(t => _chips[t].Visibility == Visibility.Visible);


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

    private int TargetCount() => _chosen.Count + (_days.IsChecked == true ? _dayVersions.Count : 0);

    private void UpdateChecklist()
    {
        var items = LibPlan.Checklist(null, null, TargetCount(), _hasPreview, _staleBanner.Visibility == Visibility.Visible, _plans.Count(p => p.Ok));
        _check.Text = LibPlan.ChecklistText(items);
        if (!_apply.IsEnabled) _apply.ToolTip = LibPlan.WhyDisabled(items, "Remover") is { Length: > 0 } why ? why : "Visualize primeiro.";
        SetDone(_sec2, TargetCount() > 0);
        SetDone(_sec3, _hasPreview && _staleBanner.Visibility != Visibility.Visible && _plans.Any(p => p.Ok));
    }

    private void UpdateStep()
    {
        UpdateChecklist();
        _step.Text = _applying ? "Gravando…"
            : Applied && !_hasPreview ? "Lib removida."
            : !_hasPreview ? "Passo 1 de 2: visualize o que vai mudar."
            : _apply.IsEnabled ? "Passo 2 de 2: confira e clique em Remover."
            : _staleBanner.Visibility == Visibility.Visible ? "Prévia desatualizada: visualize de novo."
            : "Nada a remover com esta prévia.";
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
        else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control && !_busy && Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase)
        {
            e.Handled = true;
            foreach (var t in VisibleTemplates()) _chosen.Add(t);
            ChipsChanged();
        }
        else if (e.Key == Key.Escape && _busy && _cancel.Visibility == Visibility.Visible) { e.Handled = true; _cts?.Cancel(); }
        else if (e.Key == Key.Escape && _busy) e.Handled = true;   // gravando: nao fecha
    }

    // ------------------------------------------------------------ previa

    private JenkinsClient? NewJenkins() =>
        _jenkins.IsChecked == true ? new JenkinsClient(_settings.JenkinsUrl, _settings.JenkinsUser, _settings.Password) : null;

    private async Task<List<TemplatePlan>> BuildPlansAsync(Action<int, int, string>? report, CancellationToken ct)
    {
        var chosen = _templates.Where(_chosen.Contains).ToList();
        var versions = _days.IsChecked == true ? _dayVersions : new List<string>();
        if (chosen.Count == 0 && versions.Count == 0)
            throw new LibEditException("Marque pelo menos um modelo (ou as versões de hoje).");

        using var jenkins = NewJenkins();
        var plans = new List<TemplatePlan>();
        var targets = chosen.Concat(versions).ToList();
        for (var i = 0; i < targets.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            report?.Invoke(i + 1, targets.Count, targets[i]);
            plans.Add(await TemplateLibService.PlanRemoveAsync(targets[i], _lib, _settings, jenkins, ct));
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
        var notFound = plans.Count(p => p.NotFound);
        var errors = plans.Count(p => p.Error is not null);
        _summaryPanel.Children.Clear();
        AddCount(ok, "será alterado", "serão alterados", "WarningSoftBrush", "WarningBrush");
        AddCount(notFound, "não tem a lib", "não têm a lib", "NeutralSoftBrush", "NeutralBrush");
        AddCount(errors, "com erro", "com erro", "DangerSoftBrush", "DangerBrush");

        _diffs.Clear();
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
        if (ok == 0 && plans.Count > 0 && plans.All(p => p.NotFound))
            ShowResult($"A lib {_lib} não aparece em nenhum dos destinos marcados: não há o que remover.", "warn");
        _apply.IsEnabled = ok > 0;
        _apply.ToolTip = ok > 0 ? "Remove a lib dos destinos marcados como “Será alterado”." : "Nenhum destino pode ser alterado: veja os motivos na lista.";
        UpdateStep();
    }

    private void RebuildPlanList()
    {
        _planList.Items.Clear();
        var shown = _onlyChanged.IsChecked == true ? _plans.Where(p => p.Ok).ToList() : _plans;
        foreach (var p in shown)
        {
            var (label, bg, fg) = p.Error is not null ? ("Erro", "DangerSoftBrush", "DangerBrush")
                : p.NotFound ? ("Não tem a lib", "NeutralSoftBrush", "NeutralBrush")
                : ("Será alterado", "WarningSoftBrush", "WarningBrush");
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(124) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Pill(label, bg, fg));
            var name = new TextBlock { Text = p.Template, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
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
                ShowResult("Nada a remover: nenhum destino pode ser alterado agora. Veja os motivos na lista.", "warn");
                return;
            }

            var skipped = plans.Count - ok.Count;
            var backupRoot = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MonitorSVN", "backups");
            var question = LibPlan.ConfirmText(_lib, true, ok.Count, skipped, _jenkins.IsChecked == true, _days.IsChecked == true, backupRoot) +
                           "\n(O arquivo .cmd da lib também é copiado para o backup.)";
            var confirmed = MessageDialog.Confirm(this, "Confirmar remoção", question);
            // com o Jenkins no meio, pede para digitar o nome da lib: o job nao volta sozinho
            if (confirmed && _jenkins.IsChecked == true)
                confirmed = LibPlan.NameConfirmed(InputDialog.Prompt(this, "Confirmar remoção no Jenkins", $"O job-modelo do Jenkins também será alterado.\nDigite o nome da lib ({_lib}) para confirmar:") ?? "", _lib);
            if (!confirmed)
            {
                SetBusy(false, false, "");
                ShowPlans(plans);
                return;
            }

            SetBusy(true, false, $"Gravando em {ok.Count} destino(s)…");
            using var jenkins = NewJenkins();
            var backup = await TemplateLibService.ApplyAsync(ok, _lib, jenkins, backupRoot, CancellationToken.None);
            Applied = true;
            SetBusy(false, false, "");
            ClearPreview();
            _detail.Text = "Remoção gravada. Para conferir, visualize de novo (a lib deve aparecer como “Não tem a lib”).";
            _close.Content = "Concluir";
            _lastReport = LibPlan.Report(_lib, true, ok.Select(p => p.Template), backup, DateTime.Now);
            History.Add(LibPlan.HistoryLine(_lib, true, ok.Count, DateTime.Now));
            _refreshHistory();
            ShowResult($"Lib {_lib} removida de {ok.Count} pasta(s)/job(s).\nCópia dos originais: {backup}", "ok", backup);
        }
        catch (LibEditException ex)
        {
            SetBusy(false, false, "");
            ShowResult("Não foi possível gravar. " + ex.Message + "\nSe o erro foi no Jenkins, nenhum arquivo local foi alterado.", "error");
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
