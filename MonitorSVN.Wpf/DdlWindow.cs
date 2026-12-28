using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DdlCore = global::DdlMonitor;
using MonitorSVN.Models;
using MonitorSVN.Services;
using static MonitorSVN.UiKit;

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

    private sealed record TrackRow(int Req, string Version, string Database, string Objects, string Author, string DateText, string Folder);

    private readonly AppSettings _settings;
    private readonly string _dataFolder;
    private readonly TextBox _req = new() { Width = 130, Height = 32, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Número do requisito (Req.)" };
    private readonly Button _explain = new() { Content = "Explicar", Width = 100, Height = 32, ToolTip = "Mostra o que o monitor faz com o requisito (Enter ou Ctrl+Enter)" };
    private readonly Button _generate = new() { Content = "Gerar script", Width = 110, Height = 32, Margin = new Thickness(8, 0, 0, 0),
        ToolTip = "Gera o arquivo .sql dos comandos pendentes do requisito (por banco). Só lê; não executa nada." };
    private readonly Button _generateAll = new() { Content = "Gerar todos pendentes", Width = 160, Height = 32, Margin = new Thickness(8, 0, 0, 0),
        ToolTip = "Gera de uma vez o script de todos os requisitos ainda não aplicados (um .sql por banco, na ordem do commit). Só lê; não executa nada." };
    private readonly Button _ignore = new() { Content = "Ignorar…", Width = 100, Height = 32, Margin = new Thickness(8, 0, 0, 0),
        ToolTip = "Para de conferir e avisar este requisito (ou só uma pasta de versão). Dá para desfazer." };
    private readonly Button _cancel = new() { Content = "Cancelar", Width = 90, Height = 28, Visibility = Visibility.Collapsed, Margin = new Thickness(12, 0, 0, 0) };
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
        Height = double.NaN, VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top
    };
    private readonly Button _copy = new() { Content = "Copiar resultado", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), FontSize = 12,
                                            ToolTip = "Copia a análise para mandar ao suporte" };
    private readonly Button _openFolder = new() { Content = "Abrir pasta do último script", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), FontSize = 12,
                                                  Margin = new Thickness(8, 0, 0, 0), IsEnabled = false, ToolTip = "Abre a pasta do último .sql gerado" };

    private readonly DataGrid _pendingGrid = ResumoWindow.NewGrid(double.PositiveInfinity);
    private readonly DataGrid _appliedGrid = ResumoWindow.NewGrid(double.PositiveInfinity);
    private readonly Button _rowExplain = new() { Content = "Explicar", Height = 30, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), IsEnabled = false };
    private readonly Button _rowGenerate = new() { Content = "Gerar script deste req", Height = 30, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };
    private readonly Button _rowIgnore = new() { Content = "Ignorar…", Height = 30, MinHeight = 0, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };

    private readonly ListBox _ignored = new();
    private readonly Button _remove = new() { Content = "Voltar a conferir", Height = 32, Padding = new Thickness(14, 0, 14, 0), IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };

    private List<DdlCore.State.IgnoreRule> _rules = [];
    private string? _lastFolder;
    private CancellationTokenSource? _cts;
    private bool _busy;

    public DdlWindow(Window owner, AppSettings settings, string dataFolder)
    {
        _settings = settings;
        _dataFolder = dataFolder;
        UiKit.StyleTool(this, "Conferência de DDL", 1020, 800, 760, 520);

        _explain.SetResourceReference(StyleProperty, "PrimaryButton");
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

        // ---- formulario: requisito + acoes
        var form = new WrapPanel { Orientation = Orientation.Horizontal };
        var reqLabel = FieldLabel("Requisito");
        var reqBox = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        reqBox.Children.Add(reqLabel);
        reqBox.Children.Add(_req);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
        actions.Children.Add(_explain);
        actions.Children.Add(_generate);
        actions.Children.Add(_generateAll);
        actions.Children.Add(_ignore);
        actions.Children.Add(_cancel);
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
        var resultGrid = new Grid();
        resultGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        resultGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        resultGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Place(resultGrid, _summary, 0, 0);
        Place(resultGrid, _output, 0, 1);
        var resultButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
        resultButtons.Children.Add(_copy);
        resultButtons.Children.Add(_openFolder);
        Place(resultGrid, resultButtons, 0, 2);
        _resultTab.Content = Pad(resultGrid);

        // ---- abas Nao aplicados / Aplicados
        ResumoWindow.AddColumn(_pendingGrid, "Req", nameof(TrackRow.Req), 80);
        ResumoWindow.AddColumn(_pendingGrid, "Versão", nameof(TrackRow.Version), 190);
        ResumoWindow.AddColumn(_pendingGrid, "Banco modelo", nameof(TrackRow.Database), 230);
        ResumoWindow.AddColumn(_pendingGrid, "Objetos pendentes", nameof(TrackRow.Objects), 260);
        ResumoWindow.AddColumn(_pendingGrid, "Autor", nameof(TrackRow.Author), 130);
        ResumoWindow.AddColumn(_pendingGrid, "Commit", nameof(TrackRow.DateText), 110);
        ResumoWindow.AddColumn(_appliedGrid, "Req", nameof(TrackRow.Req), 80);
        ResumoWindow.AddColumn(_appliedGrid, "Versão", nameof(TrackRow.Version), 190);
        ResumoWindow.AddColumn(_appliedGrid, "Banco modelo", nameof(TrackRow.Database), 230);
        ResumoWindow.AddColumn(_appliedGrid, "Objetos aplicados", nameof(TrackRow.Objects), 260);
        ResumoWindow.AddColumn(_appliedGrid, "Autor", nameof(TrackRow.Author), 130);
        ResumoWindow.AddColumn(_appliedGrid, "Aplicado em", nameof(TrackRow.DateText), 110);
        AutomationProperties.SetName(_pendingGrid, "Requisitos com script ainda não aplicado");
        AutomationProperties.SetName(_appliedGrid, "Requisitos com script já aplicado");

        var pendingGrid = new Grid();
        pendingGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        pendingGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Place(pendingGrid, _pendingGrid, 0, 0);
        var rowButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        rowButtons.Children.Add(_rowExplain);
        rowButtons.Children.Add(_rowGenerate);
        rowButtons.Children.Add(_rowIgnore);
        var hint = new TextBlock { Text = "Clique duas vezes em uma linha para explicar.", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        rowButtons.Children.Add(hint);
        Place(pendingGrid, rowButtons, 0, 1);
        _pendingTab.Content = Pad(pendingGrid);
        _appliedTab.Content = Pad(_appliedGrid);

        // ---- aba Ignorados
        var ignGrid = new Grid();
        ignGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        ignGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Place(ignGrid, _ignored, 0, 0);
        Place(ignGrid, _remove, 0, 1);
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
        var formCard = Card(form, new Thickness(0, 0, 0, 12));
        var feedback = new StackPanel();
        feedback.Children.Add(_progress);
        feedback.Children.Add(_banner);
        var footer = Footer(_status, CloseButton(this));

        var root = new Grid { Margin = new Thickness(24, 20, 24, 20) };
        for (var i = 0; i < 5; i++)
            root.RowDefinitions.Add(new RowDefinition { Height = i == 3 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        Grid.SetRow(header, 0); Grid.SetRow(formCard, 1); Grid.SetRow(feedback, 2); Grid.SetRow(tabsCard, 3); Grid.SetRow(footer, 4);
        root.Children.Add(header); root.Children.Add(formCard); root.Children.Add(feedback); root.Children.Add(tabsCard); root.Children.Add(footer);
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
        _ignored.SelectionChanged += (_, _) => _remove.IsEnabled = _ignored.SelectedIndex >= 0;
        _pendingGrid.SelectionChanged += (_, _) =>
        {
            var has = _pendingGrid.SelectedItem is TrackRow;
            _rowExplain.IsEnabled = _rowGenerate.IsEnabled = _rowIgnore.IsEnabled = has && !_busy;
        };
        _pendingGrid.MouseDoubleClick += async (_, _) => { if (_pendingGrid.SelectedItem is TrackRow row) await ExplainReqAsync(row.Req); };
        _appliedGrid.MouseDoubleClick += async (_, _) => { if (_appliedGrid.SelectedItem is TrackRow row) await ExplainReqAsync(row.Req); };
        _rowExplain.Click += async (_, _) => { if (_pendingGrid.SelectedItem is TrackRow row) await ExplainReqAsync(row.Req); };
        _rowGenerate.Click += async (_, _) => { if (_pendingGrid.SelectedItem is TrackRow row) { _req.Text = row.Req.ToString(); await GenerateAsync(all: false); } };
        _rowIgnore.Click += async (_, _) => { if (_pendingGrid.SelectedItem is TrackRow row) await IgnoreAsync(row.Req, row.Folder); };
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
        };

        AutomationProperties.SetName(_req, "Número do requisito");
        AutomationProperties.SetName(_ignored, "Requisitos ignorados");
        AutomationProperties.SetName(_output, "Resultado da análise");

        Loaded += async (_, _) =>
        {
            _req.Focus();
            await RefreshTrackingAsync();
            SetStatus("Digite o número do requisito e tecle Enter. Só lê: não grava nada e não altera bancos.");
        };
        Closed += (_, _) => { _cts?.Cancel(); _bannerTimer.Stop(); };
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
        if (int.TryParse(_req.Text.Trim().Replace("Req.", "", StringComparison.OrdinalIgnoreCase).Trim(), out req) && req > 0) return true;
        ShowBanner("Informe o número do requisito (só dígitos).", Kind.Warning, hideAfterSeconds: 6);
        _req.Focus();
        return false;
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
        try { await work(ct); }
        catch (OperationCanceledException) { ShowBanner("Operação cancelada.", Kind.Info, hideAfterSeconds: 6); SetStatus("Cancelado."); }
        catch (Exception ex)
        {
            AppLog.Warn("Conferencia de DDL falhou.", ex);
            ShowBanner("Não foi possível concluir: " + ex.Message, Kind.Error);
        }
        finally { SetBusy(false); }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _cancel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        foreach (var b in new[] { _explain, _generate, _generateAll, _ignore }) b.IsEnabled = !busy;
        var has = _pendingGrid.SelectedItem is TrackRow;
        _rowExplain.IsEnabled = _rowGenerate.IsEnabled = _rowIgnore.IsEnabled = has && !busy;
        AutomationProperties.SetHelpText(_progress, busy ? "Em andamento" : "");
    }

    // ------------------------------------------------------------ explicar

    private Task ExplainAsync() => TryReq(out var req) ? ExplainReqAsync(req) : Task.CompletedTask;

    private async Task ExplainReqAsync(int req)
    {
        _req.Text = req.ToString();
        await RunAsync("Consultando SVN, Diário e MySQL…", async ct =>
        {
            var (text, summary) = await DdlWatch.ExplainWithSummaryAsync(_settings, _dataFolder, req, ct);
            _output.Text = text;
            _tabs.SelectedItem = _resultTab;
            ShowSummary(req, summary);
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
        var chipText = new TextBlock { Text = $"Req {req}: {text}", FontWeight = FontWeights.SemiBold, FontSize = 13 };
        chipText.SetResourceReference(TextBlock.ForegroundProperty, fore);
        chip.Child = chipText;
        AutomationProperties.SetName(chip, $"Req {req}: {text}");
        _summary.Children.Add(chip);

        foreach (var f in s.Folders)
        {
            var detail = f.Note ?? $"{f.Pending} pendente(s), {f.Applied} aplicado(s), {f.Manual} para conferir à mão";
            var line = new TextBlock { Text = $"{f.Folder}" + (f.Database is null ? "" : $"  ·  {f.Database}") + $"  ·  {detail}", FontSize = 12, Margin = new Thickness(2, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
            line.SetResourceReference(TextBlock.ForegroundProperty, f.Pending > 0 ? "WarningBrush" : "TextMutedBrush");
            _summary.Children.Add(line);
        }
        _summary.Visibility = Visibility.Visible;
    }

    // ------------------------------------------------------------ gerar script

    private async Task GenerateAsync(bool all)
    {
        var req = 0;
        if (!all && !TryReq(out req)) return;
        await RunAsync(all ? "Conferindo todos os requisitos pendentes e gerando o script…" : "Conferindo o requisito e gerando o script…", async ct =>
        {
            var (message, folder) = all
                ? await DdlWatch.GenerateAllPendingAsync(_settings, _dataFolder, ct)
                : await DdlWatch.GenerateScriptAsync(_settings, _dataFolder, req, ct);
            _output.Text = message;
            _summary.Visibility = Visibility.Collapsed;
            _tabs.SelectedItem = _resultTab;
            _lastFolder = folder;
            _openFolder.IsEnabled = folder is not null;
            if (folder is null) { ShowBanner("Nada a gerar. Veja o motivo no resultado.", Kind.Info, hideAfterSeconds: 10); SetStatus("Nada a gerar."); return; }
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

    private async Task UnignoreAsync()
    {
        if (_ignored.SelectedIndex < 0 || _ignored.SelectedIndex >= _rules.Count) return;
        var r = _rules[_ignored.SelectedIndex];
        try
        {
            await DdlWatch.UnignoreAsync(_dataFolder, r.Req, r.Folder, CancellationToken.None);
            ShowBanner($"Req {r.Req} volta a ser conferido na próxima varredura.", Kind.Success, hideAfterSeconds: 8);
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
            _pendingGrid.ItemsSource = t.Pending.Select(w => new TrackRow(w.Req, DdlCore.Database.VersionDatabaseMapper.LastSegment(w.Folder), w.PendingDatabase,
                string.Join(", ", w.PendingObjects), w.Author, w.Date.LocalDateTime.ToString("dd/MM HH:mm"), w.Folder)).ToList();
            _appliedGrid.ItemsSource = t.Applied.Select(a => new TrackRow(a.Req, DdlCore.Database.VersionDatabaseMapper.LastSegment(a.Folder), a.Database,
                string.Join(", ", a.Objects), a.Author, a.AppliedAt.LocalDateTime.ToString("dd/MM HH:mm"), a.Folder)).ToList();
            _pendingTab.Header = $"Não aplicados ({t.Pending.Count})";
            _appliedTab.Header = $"Aplicados ({t.Applied.Count})";
            _ignoredTab.Header = $"Ignorados ({_rules.Count})";
            _ignored.Items.Clear();
            foreach (var r in _rules)
                _ignored.Items.Add($"Req {r.Req}  ·  {r.Folder ?? AllFolders}  ·  desde {r.Date.LocalDateTime:dd/MM/yyyy}" + (r.Note.Length > 0 ? "  ·  " + r.Note : ""));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or DdlCore.State.StateException)
        {
            SetStatus("Não foi possível ler o acompanhamento: " + ex.Message);
        }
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
}
