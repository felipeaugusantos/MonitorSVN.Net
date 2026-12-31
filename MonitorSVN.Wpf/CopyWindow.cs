using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MonitorSVN.Services;
using static MonitorSVN.LibDialogKit;

namespace MonitorSVN;

/// <summary>
/// Copiar Local / Copiar Cloud: procura a pasta de destino, mostra as validacoes de seguranca, copia os ZIPs
/// (verificados por SHA-256) e limpa da origem so o que foi copiado. A logica esta em CopyRules/CopyService.
/// </summary>
public sealed class CopyWindow : Window
{
    private sealed record Option(string Path, bool ToCreate, string? Note = null)
    {
        public override string ToString() => (ToCreate ? $"{Path}   (pasta nova, será criada)" : Path) + (Note is null ? "" : "   " + Note);
    }

    private static readonly string[] StepNames = { "Destino", "Validações", "Cópia", "Resultado" };

    private readonly Func<CancellationToken, Task<IReadOnlyList<string>>>? _listJobs;
    private readonly CopyIgnore.Rule? _ignoreRule;

    private readonly string _project;
    private readonly string _name;
    private readonly bool _cloud;
    private readonly string _title;
    private readonly List<string> _roots;
    private readonly CancellationTokenSource _cts = new();
    private readonly ProjectAnalyzer? _analyzer;

    private readonly TextBlock _info = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _bar = new() { Height = 8, Margin = new Thickness(0, 12, 0, 0), IsIndeterminate = true };
    private readonly TextBlock _barText = new() { FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
    private readonly ListBox _list = new() { Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed, MaxHeight = 220 };
    private readonly StackPanel _checksBox = new() { Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
    private readonly StackPanel _checkRows = new();
    private readonly Expander _checkDetails = new() { Header = "Ver detalhes", IsExpanded = true, Margin = new Thickness(0, 2, 0, 0) };
    private readonly Dictionary<Option, TextBlock> _marks = new();
    private readonly StackPanel _checkSummary = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
    private readonly Button _revalidate = new() { Content = "Validar de novo", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
    private readonly StackPanel _banners = new();
    private readonly StackPanel _result = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 12, 0, 0) };
    private readonly List<Border> _stepPills = new();
    private readonly List<TextBlock> _stepTexts = new();
    private readonly Button _go = new() { Content = "Copiar e limpar a origem", MinWidth = 190, Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), Visibility = Visibility.Collapsed };
    private readonly Button _cancel = new() { Content = "Cancelar", Width = 110, Height = 34, ToolTip = "Cancela sem alterar nada no destino." };
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly HashSet<string> _seenFiles = new();
    private DateTime _copyStart;
    private double _percent;

    private bool _copying;
    private bool _finished;
    private int _refreshVersion;

    public CopyWindow(Window owner, string projectPath, bool cloud, IEnumerable<string> targetRoots, ProjectAnalyzer? analyzer = null,
        Func<CancellationToken, Task<IReadOnlyList<string>>>? listJobs = null, IEnumerable<string>? ignoreRules = null)
    {
        _ignoreRule = ignoreRules is null ? null : CopyIgnore.Match(System.IO.Path.GetFileName(projectPath.TrimEnd('\\', '/')), ignoreRules);
        _analyzer = analyzer;
        _listJobs = listJobs;
        _project = projectPath.TrimEnd('\\', '/');
        _name = System.IO.Path.GetFileName(_project);
        _cloud = cloud;
        _title = CopyRules.TitleFor(cloud);
        _roots = targetRoots.ToList();

        UiKit.StyleDialog(this, owner, $"{_title} — {_name}", 780);

        MaxHeight = Math.Max(420, SystemParameters.WorkArea.Height - 40);
        _go.SetResourceReference(StyleProperty, "PrimaryButton");
        AutomationProperties.SetName(_go, "Copiar e limpar a origem");
        AutomationProperties.SetName(_cancel, "Cancelar");
        AutomationProperties.SetLiveSetting(_info, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_barText, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_result, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(_list, "Destinos encontrados");
        AutomationProperties.SetName(_bar, "Progresso da cópia");

        // ---- cabecalho: projeto, tipo e origem
        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock { Text = _name, FontSize = 20, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 560 });
        var kind = Pill(cloud ? "Cloud" : "Local", "PrimarySoftBrush", "PrimaryBrush");
        kind.Margin = new Thickness(10, 0, 0, 0);
        titleRow.Children.Add(kind);
        head.Children.Add(titleRow);
        var srcRow = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        srcRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        srcRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var src = new TextBlock { Text = "Origem: " + ShortPath(_project), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = _project, VerticalAlignment = VerticalAlignment.Center };
        Muted(src);
        var copySrc = new Button { Content = "Copiar caminho", Height = 28, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(8, 0, 0, 0) };
        copySrc.Click += (_, _) => copySrc.Content = TryCopyToClipboard(_project) ? "✓ Copiado" : "Não foi possível copiar";
        AutomationProperties.SetName(copySrc, "Copiar o caminho da origem");
        Grid.SetColumn(copySrc, 1);
        srcRow.Children.Add(src);
        srcRow.Children.Add(copySrc);
        head.Children.Add(srcRow);

        // ---- etapas
        var steps = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        for (var i = 0; i < StepNames.Length; i++)
        {
            var t = new TextBlock { Text = $"{i + 1}  {StepNames[i]}", FontSize = 12.5, FontWeight = FontWeights.SemiBold };
            var pill = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(0, 0, 8, 0), BorderThickness = new Thickness(1), Child = t };
            _stepPills.Add(pill);
            _stepTexts.Add(t);
            steps.Children.Add(pill);
        }
        SetStep(0);

        _checksBox.Children.Add(UiKit.FieldLabel("Validações de segurança"));
        _checksBox.Children.Add(_checkSummary);
        _checkDetails.Content = _checkRows;
        // sem rolagem horizontal, o caminho do destino quebra linha
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        // a coluna do selo acompanha o maior ("Bloqueado" nao cabia em largura fixa)
        Grid.SetIsSharedSizeScope(_checkRows, true);
        _checksBox.Children.Add(_checkDetails);
        _checksBox.Children.Add(_revalidate);

        var panel = new StackPanel { Margin = new Thickness(20, 20, 20, 8) };
        panel.Children.Add(head);
        panel.Children.Add(steps);
        panel.Children.Add(_banners);
        panel.Children.Add(_info);
        panel.Children.Add(_bar);
        panel.Children.Add(_barText);
        panel.Children.Add(_list);
        panel.Children.Add(_checksBox);
        panel.Children.Add(_result);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(20, 8, 20, 16) };
        buttons.Children.Add(_go);
        buttons.Children.Add(_cancel);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel };
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(buttons, 1);
        root.Children.Add(scroll);
        root.Children.Add(buttons);
        Content = root;

        _cancel.Click += (_, _) => OnCancel();
        _go.Click += async (_, _) => await StartCopyAsync();
        _revalidate.Click += async (_, _) => await RefreshChecksAsync();
        _list.SelectionChanged += async (_, _) => await RefreshChecksAsync();
        _clock.Tick += (_, _) => UpdateBarText();
        PreviewKeyDown += (_, e) =>
        {
            // Esc cancela (como o botao Cancelar); durante a copia so o botao Cancelar age
            if (e.Key == Key.Escape && !_copying) { e.Handled = true; OnCancel(); }
        };
        Closing += (_, e) => { if (_copying) e.Cancel = true; };   // durante a copia, so pelo botao Cancelar
        Closed += (_, _) => _clock.Stop();
        Loaded += async (_, _) => await SearchAsync();
    }

    // ---------------------------------------------------------------- apresentacao

    /// <summary>Destaca a etapa atual (0 a 3); as anteriores ficam com ✓.</summary>
    private void SetStep(int active)
    {
        for (var i = 0; i < _stepPills.Count; i++)
        {
            var pill = _stepPills[i];
            var text = _stepTexts[i];
            string bg, fg;
            if (i < active) { bg = "SuccessSoftBrush"; fg = "SuccessBrush"; text.Text = $"✓  {StepNames[i]}"; }
            else if (i == active) { bg = "PrimarySoftBrush"; fg = "PrimaryBrush"; text.Text = $"{i + 1}  {StepNames[i]}"; }
            else { bg = "SurfaceAltBrush"; fg = "TextMutedBrush"; text.Text = $"{i + 1}  {StepNames[i]}"; }
            pill.SetResourceReference(Border.BackgroundProperty, bg);
            pill.SetResourceReference(Border.BorderBrushProperty, i == active ? "PrimaryBrush" : bg);
            text.SetResourceReference(TextBlock.ForegroundProperty, fg);
        }
        var names = string.Join(", ", StepNames.Select((n, i) => i < active ? n + " concluída" : i == active ? n + " em andamento" : n));
        foreach (var p in _stepPills) AutomationProperties.SetHelpText(p, "Etapas: " + names);
    }

    private void AddBanner(string bg, string fg, string text, bool bold = false)
    {
        var tb = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        var b = Banner(bg, fg, tb);
        b.Visibility = Visibility.Visible;
        _banners.Children.Add(b);
    }

    private void UpdateBarText()
    {
        var secs = (int)(DateTime.Now - _copyStart).TotalSeconds;
        _barText.Text = $"{_percent:0}%  ·  {_seenFiles.Count} arquivo(s)  ·  {secs / 60:00}:{secs % 60:00}";
    }

    private UIElement DestinationCard(Option o)
    {
        var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel();
        var path = new TextBlock { Text = o.Path, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
        var mark = new TextBlock { Text = "✓ ", FontWeight = FontWeights.SemiBold, Visibility = Visibility.Collapsed };
        mark.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryBrush");
        _marks[o] = mark;
        // DockPanel: num StackPanel horizontal o caminho nao quebra linha e sai cortado
        var pathLine = new DockPanel();
        DockPanel.SetDock(mark, Dock.Left);
        pathLine.Children.Add(mark);
        pathLine.Children.Add(path);
        left.Children.Add(pathLine);
        var tags = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        var state = o.ToCreate ? Pill("Pasta nova (será criada)", "WarningSoftBrush", "WarningBrush") : Pill("Existente", "SuccessSoftBrush", "SuccessBrush");
        state.Margin = new Thickness(0, 0, 8, 0);
        tags.Children.Add(state);
        if (o.Note is not null)
        {
            var note = Pill(o.Note, "WarningSoftBrush", "WarningBrush");
            tags.Children.Add(note);
        }
        left.Children.Add(tags);
        if (o.ToCreate)
        {
            var why = new TextBlock { Text = "Nenhuma pasta com este nome existe; ela será criada ao copiar.", FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            Muted(why);
            left.Children.Add(why);
        }
        g.Children.Add(left);
        if (!o.ToCreate)
        {
            var open = new Button { Content = "Abrir pasta", Height = 28, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            open.Click += (_, _) => OpenFolder(o.Path);
            AutomationProperties.SetName(open, "Abrir a pasta " + o.Path);
            Grid.SetColumn(open, 1);
            g.Children.Add(open);
        }
        return g;
    }

    private void OpenFolder(string path)
    {
        try
        {
            if (Directory.Exists(path))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            AppLog.Warn($"{_title}: nao foi possivel abrir a pasta {path}.", ex);
        }
    }

    /// <summary>Caminho longo vira "…\\pasta\\projeto" (o completo fica no tooltip).</summary>
    public static string ShortPath(string path)
    {
        var parts = path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        return path.Length <= 60 || parts.Length <= 2 ? path : "…\\" + string.Join("\\", parts[^2..]);
    }

    private static string User => Environment.UserName;

    private void Audit(string result, string? destination = null, string reason = "") =>
        AppLog.Info($"{_title} {result} | usuario={User} | projeto={_name} | origem={_project} | destino={destination} | motivo={reason}");

    private void OnCancel()
    {
        if (_finished) { Close(); return; }
        _cts.Cancel();
        if (!_copying) { Audit("cancelado", reason: "usuario cancelou"); Close(); }
        else { _cancel.IsEnabled = false; _info.Text = "Cancelando…"; }
    }

    // ---------------------------------------------------------------- 1. procurar o destino

    private async Task SearchAsync()
    {
        _info.Text = $"Procurando destino para {_name}…";
        List<string> roots;
        try { roots = await Reachability.ExistingAsync(_roots, Reachability.DefaultTimeout, ct: _cts.Token); }
        catch (OperationCanceledException)
        {
            Audit("cancelado", reason: "busca de destino cancelada");
            Close();
            return;
        }
        if (roots.Count == 0)
        {
            Fail("Nenhum destino de rede configurado foi encontrado:\n\n" + string.Join("\n", _roots), "destinos de rede nao encontrados");
            return;
        }

        List<string> found;
        try
        {
            var progress = new Progress<string>(p => { if (!_finished) _info.Text = "Procurando em:\n" + p; });
            var names = CopyRules.DestinationNames(_name, _cloud);
            found = await Task.Run(() => DestinationFinder.Find(roots, names, progress, _cts.Token), _cts.Token);
        }
        catch (OperationCanceledException)
        {
            Audit("cancelado", reason: "busca de destino cancelada");
            Close();
            return;
        }

        // regra de release: a ultima de cada versao vai para VERSOES, as demais para _VERSOES_INDIVIDUAIS (so consulta o Jenkins)
        var verdict = ReleaseVerdict.Unknown;
        string? latest = null, releaseNote = null;
        IReadOnlyList<string> jobs = Array.Empty<string>();
        if (_listJobs is not null && ReleaseRules.Parse(_name) is not null)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                jobs = await _listJobs(timeout.Token);
                (verdict, latest) = ReleaseRules.Evaluate(_name, jobs);
                releaseNote = verdict == ReleaseVerdict.Latest
                    ? "Esta é a última release desta versão: o destino é a pasta VERSOES."
                    : $"Esta não é a última release (a última é {latest}): o destino é _VERSOES_INDIVIDUAIS.";
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested) { Audit("cancelado", reason: "consulta ao Jenkins cancelada"); Close(); return; }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or UriFormatException or System.Text.Json.JsonException)
            {
                AppLog.Warn($"{_title}: nao foi possivel consultar a ultima release no Jenkins.", ex);
                releaseNote = "Não foi possível consultar o Jenkins; a regra da última release não foi aplicada.";
            }
        }
        var mainRoot = CopyRules.DefaultTargetRoots[0];
        bool InMain(string p) => CopyRules.IsInside(p, mainRoot);
        bool InIndividual(string p) => CopyRules.IsInside(p, CopyRules.IndividualRoot);
        var options = found.Select(p => new Option(p, false, verdict switch
        {
            ReleaseVerdict.NotLatest when InMain(p) => "⚠ não é a última release: deveria estar em _VERSOES_INDIVIDUAIS",
            ReleaseVerdict.Latest when InIndividual(p) => "⚠ última release: normalmente vai para VERSOES",
            _ => null
        })).OrderBy(o => o.Note is null ? 0 : 1).ToList();
        if (options.Count == 0)
        {
            var individualProposal = roots.Any(r => string.Equals(r.TrimEnd('\\'), CopyRules.IndividualRoot, StringComparison.OrdinalIgnoreCase))
                ? CopyRules.NewDestinationFor(_name, _cloud) : null;
            string? proposed = individualProposal;
            if (verdict == ReleaseVerdict.Latest && roots.Any(r => string.Equals(r.TrimEnd('\\'), mainRoot, StringComparison.OrdinalIgnoreCase)))
            {
                // pasta do cliente em VERSOES: a mesma onde estao as outras releases desta versao
                var siblings = ReleaseRules.Releases(_name, jobs)
                    .Where(j => !string.Equals(j, _name, StringComparison.OrdinalIgnoreCase)).Take(5)
                    .SelectMany(j => CopyRules.DestinationNames(j, _cloud)).ToList();
                var parent = siblings.Count == 0 ? null : await Task.Run(() =>
                    DestinationFinder.Find(new List<string> { mainRoot }, siblings, null, _cts.Token)
                        .Select(System.IO.Path.GetDirectoryName).FirstOrDefault(d => d is not null), _cts.Token);
                if (parent is not null)
                    proposed = System.IO.Path.Combine(parent, _cloud ? _name : _name + "_LOCAL");
                else
                    releaseNote += " Não achei em VERSOES a pasta das outras releases; será proposta _VERSOES_INDIVIDUAIS.";
            }
            if (proposed is null)
            {
                Fail($"Não foi encontrada pasta de destino com o mesmo nome do projeto:\n{_name}", "pasta de destino nao encontrada");
                return;
            }
            options.Add(new Option(proposed, true));
            _info.Text = "Não foi encontrada pasta de destino para este projeto. Ao continuar, ela será criada.";
        }
        else
        {
            _info.Text = options.Count > 1
                ? "Foi encontrada mais de uma pasta de destino. Selecione o correto antes de continuar."
                : "Confira o destino e as validações antes de continuar.";
            if (options.Count > 1) Audit("destinos_encontrados", reason: $"{options.Count} destinos encontrados; aguardando escolha");
        }

        if (_ignoreRule is { } ig)
        {
            var what = ig.Label.Length == 0 ? $"regra {ig.Pattern}" : $"{ig.Label} (regra {ig.Pattern})";
            AddBanner("DangerSoftBrush", "DangerBrush", $"⚠ Esta cópia está marcada para ser ignorada: {what}. Confirme se realmente deve copiar.", bold: true);
            Audit("aviso_ignorar", reason: $"regra de cópia ignorada: {what}");
        }
        if (releaseNote is not null)
        {
            var warn = verdict != ReleaseVerdict.Latest || releaseNote.Contains("Não achei em VERSOES");
            if (warn) AddBanner("WarningSoftBrush", "WarningBrush", releaseNote);
            else AddBanner("PrimarySoftBrush", "PrimaryBrush", releaseNote);
        }
        _bar.Visibility = Visibility.Collapsed;
        _list.Items.Clear();
        foreach (var o in options)
        {
            var item = new ListBoxItem { Content = DestinationCard(o), Tag = o, Padding = new Thickness(8, 6, 8, 6) };
            AutomationProperties.SetName(item, "Destino " + o);
            _list.Items.Add(item);
        }
        _list.Visibility = Visibility.Visible;
        _checksBox.Visibility = Visibility.Visible;
        _go.Visibility = Visibility.Visible;
        _go.IsDefault = true;
        SetStep(1);
        _list.SelectedIndex = 0;
    }

    // ---------------------------------------------------------------- 2. validacoes de seguranca

    private Option? Selected => (_list.SelectedItem as ListBoxItem)?.Tag as Option;

    private async Task<List<CopyRules.Check>> ComputeChecksAsync(Option option) =>
        await Task.Run(() => CopyRules.SafetyChecks(_project, option.Path, _roots, _cloud, _analyzer));

    private async Task RefreshChecksAsync()
    {
        if (Selected is not { } option || _copying) return;
        var version = ++_refreshVersion;
        foreach (var m in _marks) m.Value.Visibility = m.Key == option ? Visibility.Visible : Visibility.Collapsed;
        _checkDetails.IsExpanded = true;
        _go.IsEnabled = false;
        _go.ToolTip = "Aguarde: validando o destino.";
        _revalidate.IsEnabled = false;
        _checkSummary.Children.Clear();
        _checkRows.Children.Clear();
        var wait = new TextBlock { Text = "Validando…" };
        Muted(wait);
        _checkRows.Children.Add(wait);
        var checks = await ComputeChecksAsync(option);
        if (version != _refreshVersion) return;   // escolheu outro destino enquanto validava

        _revalidate.IsEnabled = true;
        _checkRows.Children.Clear();
        foreach (var c in checks)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = "selo", MinWidth = 100 });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(c.Ok ? Pill("✔ OK", "SuccessSoftBrush", "SuccessBrush") : Pill("✖ Bloqueado", "DangerSoftBrush", "DangerBrush"));
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 0, 0, 0) };
            text.Inlines.Add(new System.Windows.Documents.Run(c.Label + ": ") { FontWeight = FontWeights.SemiBold });
            text.Inlines.Add(new System.Windows.Documents.Run(c.Detail));
            if (!c.Ok) text.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            AutomationProperties.SetName(row, $"{(c.Ok ? "OK" : "Bloqueado")}: {c.Label}: {c.Detail}");
            _checkRows.Children.Add(row);
        }
        var blocked = checks.Where(c => !c.Ok).ToList();
        _checkSummary.Children.Add(blocked.Count == 0
            ? Pill($"{checks.Count} de {checks.Count} validações OK", "SuccessSoftBrush", "SuccessBrush")
            : Pill($"{blocked.Count} bloqueio(s)", "DangerSoftBrush", "DangerBrush"));
        _checkDetails.IsExpanded = blocked.Count > 0;
        _go.IsEnabled = blocked.Count == 0;
        _go.ToolTip = blocked.Count == 0 ? "Copia os ZIPs para o destino e limpa a origem."
            : "Bloqueado por: " + string.Join("; ", blocked.Select(c => c.Label));
        if (blocked.Count > 0)
            Audit("bloqueado", option.Path, string.Join("; ", blocked.Select(c => $"{c.Label}: {c.Detail}")));
    }

    // ---------------------------------------------------------------- 3. copiar

    private async Task StartCopyAsync()
    {
        if (Selected is not { } option) return;
        _go.IsEnabled = false;
        _list.IsEnabled = false;
        _revalidate.IsEnabled = false;

        // ate aqui o operador pode ter demorado: valida de novo com o que esta no disco agora
        var blocked = (await ComputeChecksAsync(option)).Where(c => !c.Ok).ToList();
        if (blocked.Count > 0)
        {
            Audit("bloqueado", option.Path, string.Join("; ", blocked.Select(c => $"{c.Label}: {c.Detail}")));
            Fail("A situação da pasta mudou e a cópia foi bloqueada:\n\n" + string.Join("\n", blocked.Select(c => $"- {c.Label}: {c.Detail}")), null);
            return;
        }

        ProjectLock projectLock;
        try { projectLock = new ProjectLock(_project, _title).Acquire(); }
        catch (ProjectLockedException ex)
        {
            Fail($"Cópia não iniciada: projeto em uso: {ex.Message}.", $"projeto em uso: {ex.Message}", option.Path);
            return;
        }

        _copying = true;
        _list.Visibility = Visibility.Collapsed;
        _checksBox.Visibility = Visibility.Collapsed;
        _go.Visibility = Visibility.Collapsed;
        _bar.Visibility = Visibility.Visible;
        _bar.IsIndeterminate = false;
        _bar.Maximum = 100;
        _bar.Value = 0;
        _info.Text = $"Copiando {_name} para {option.Path}";
        _cancel.ToolTip = "Cancela a cópia. Nada é alterado no destino.";
        SetStep(2);
        _seenFiles.Clear();
        _copyStart = DateTime.Now;
        _percent = 0;
        _barText.Visibility = Visibility.Visible;
        UpdateBarText();
        _clock.Start();
        Audit("iniciado", option.Path);

        try
        {
            if (option.ToCreate)
            {
                Directory.CreateDirectory(option.Path);
                Audit("destino_criado", option.Path, "pasta criada");
            }

            var progress = new Progress<CopyProgress>(p =>
            {
                if (p.BytesTotal > 0) { _percent = p.BytesDone * 100.0 / p.BytesTotal; _bar.Value = _percent; }
                if (p.Phase != "Finalizando" && p.File.Length > 0) _seenFiles.Add(p.File);
                _info.Text = p.Phase == "Finalizando" ? "Finalizando…" : $"{p.Phase}: {p.File}";
                UpdateBarText();
            });
            var result = await CopyService.CopyAsync(_project, option.Path, progress, _cts.Token);
            Succeed(option.Path, result);
        }
        catch (OperationCanceledException)
        {
            Audit("cancelado", option.Path, "operador cancelou a copia; nada foi alterado no destino");
            _copying = false;
            projectLock.Release();
            Close();
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Audit("erro", option.Path, ex.Message);
            Fail($"Erro ao copiar arquivos:\n{ex.Message}", null);
        }
        finally
        {
            _copying = false;
            projectLock.Release();
        }
    }

    private void Succeed(string destination, CopyResult result)
    {
        var hashes = string.Join("; ", result.Hashes.OrderBy(h => h.Key).Select(h => $"sha256_{h.Key.ToLowerInvariant().Replace('.', '_')}={h.Value}"));
        var reason = $"{result.CopiedFiles} arquivo(s) copiado(s) e verificado(s); origem_limpa={result.CleanedItems} ZIP(s) copiado(s); preservado=comandosCMD";
        if (result.RemainingItems.Count > 0) reason += $"; mantidos_na_origem={string.Join(", ", result.RemainingItems)}";
        if (result.OnlyInDestination.Count > 0) reason += $"; so_no_destino={string.Join(", ", result.OnlyInDestination)}";
        if (hashes.Length > 0) reason += "; " + hashes;

        var copied = TryCopyToClipboard(destination);

        if (result.CleanupError is not null)
            Audit("erro_limpeza", destination, $"{reason}; limpeza_falhou={result.CleanupError}");
        else
            Audit("concluido", destination, reason);

        EndUi();
        var ok = Banner("SuccessSoftBrush", "SuccessBrush", new TextBlock { Text = "Cópia concluída e verificada no destino.", FontWeight = FontWeights.SemiBold });
        ok.Visibility = Visibility.Visible;
        _result.Children.Add(ok);

        _result.Children.Add(UiKit.FieldLabel("Destino"));
        var dest = new TextBlock { Text = destination, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
        _result.Children.Add(dest);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var open = new Button { Content = "Abrir pasta de destino", Height = 34, MinHeight = 0, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0) };
        open.Click += (_, _) => OpenFolder(destination);
        var copy = new MenuItem { Header = copied ? "✓ Caminho copiado" : "Copiar caminho" };
        copy.Click += (_, _) => copy.Header = TryCopyToClipboard(destination) ? "✓ Caminho copiado" : "Não foi possível copiar";
        var more = new Button { Content = "Mais ▾", Height = 34, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0) };
        more.ContextMenu = new ContextMenu { PlacementTarget = more, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, Items = { copy } };
        more.Click += (_, _) => more.ContextMenu.IsOpen = true;
        AutomationProperties.SetName(open, "Abrir a pasta de destino");
        AutomationProperties.SetName(more, "Mais ações do destino");
        actions.Children.Add(open);
        actions.Children.Add(more);
        _result.Children.Add(actions);
        var note = new TextBlock { Text = copied ? "O caminho já foi copiado para a área de transferência." : "Não foi possível copiar o caminho automaticamente (use Mais).", FontSize = 12.5, Margin = new Thickness(0, 6, 0, 0) };
        Muted(note);
        _result.Children.Add(note);

        if (result.CleanupError is not null)
        {
            var warn = Banner("DangerSoftBrush", "DangerBrush", new TextBlock
            {
                Text = $"A limpeza da pasta de origem falhou e deve ser feita manualmente, preservando comandosCMD.\n{result.CleanupError}",
                TextWrapping = TextWrapping.Wrap
            });
            warn.Visibility = Visibility.Visible;
            warn.Margin = new Thickness(0, 12, 0, 0);
            _result.Children.Add(warn);
        }
        else
        {
            var cleaned = new TextBlock
            {
                Text = result.RemainingItems.Count > 0
                    ? "Os ZIPs copiados foram removidos da origem."
                    : "A pasta de origem foi limpa, mantendo apenas comandosCMD.",
                Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap
            };
            _result.Children.Add(cleaned);
        }
        if (result.RemainingItems.Count > 0)
            _result.Children.Add(ListSection($"Continuam na origem ({result.RemainingItems.Count}): não foram copiados", result.RemainingItems));
        if (result.OnlyInDestination.Count > 0)
            _result.Children.Add(ListSection($"Já existiam no destino ({result.OnlyInDestination.Count}): não fazem parte desta cópia e não foram apagados", result.OnlyInDestination));
        _result.Visibility = Visibility.Visible;
    }

    private static Expander ListSection(string header, List<string> items)
    {
        var list = new StackPanel { Margin = new Thickness(8, 4, 0, 0) };
        foreach (var n in items.Take(10)) list.Children.Add(new TextBlock { Text = "•  " + n, TextWrapping = TextWrapping.Wrap });
        if (items.Count > 10)
        {
            var more = new TextBlock { Text = $"… e mais {items.Count - 10}" };
            Muted(more);
            list.Children.Add(more);
        }
        return new Expander { Header = header, Content = list, IsExpanded = items.Count <= 3, Margin = new Thickness(0, 10, 0, 0) };
    }

    private bool TryCopyToClipboard(string text)
    {
        try { Clipboard.SetText(text); return true; }
        catch (System.Runtime.InteropServices.COMException) { return false; }
    }

    private void Fail(string message, string? auditReason, string? destination = null)
    {
        if (auditReason is not null) Audit("bloqueado", destination, auditReason);
        Finish(message);
    }

    private void Finish(string text)
    {
        EndUi();
        var b = Banner("DangerSoftBrush", "DangerBrush", new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        b.Visibility = Visibility.Visible;
        b.Margin = new Thickness(0);
        _result.Children.Add(b);
        _result.Visibility = Visibility.Visible;
    }

    /// <summary>Estado final comum (sucesso ou falha): esconde o que era da copia e deixa so Fechar.</summary>
    private void EndUi()
    {
        _finished = true;
        _clock.Stop();
        SetStep(3);
        _info.Text = "";
        _info.Visibility = Visibility.Collapsed;
        _bar.Visibility = Visibility.Collapsed;
        _barText.Visibility = Visibility.Collapsed;
        _list.Visibility = Visibility.Collapsed;
        _checksBox.Visibility = Visibility.Collapsed;
        _go.Visibility = Visibility.Collapsed;
        _go.IsDefault = false;
        _result.Children.Clear();
        _cancel.IsEnabled = true;
        _cancel.Content = "Fechar";
        _cancel.ToolTip = null;
        _cancel.IsDefault = true;
        _cancel.Focus();
    }
}
