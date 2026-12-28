using System.Diagnostics;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MonitorSVN.Models;
using MonitorSVN.Services;
using static MonitorSVN.UiKit;

namespace MonitorSVN;

/// <summary>
/// Sobre: identidade do app (versao, compilacao, instancia), faixa de atualizacao com acoes, informacoes e pastas, um
/// diagnostico para o suporte e os atalhos por tema. So le: nada e gravado, e a verificacao de versao nova nunca
/// copia nem executa nada.
/// </summary>
public sealed class AboutWindow : Window
{
    private static int s_lastTab;

    private readonly TextBlock _hash = new() { Text = "calculando…", TextWrapping = TextWrapping.Wrap, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressBar _hashProgress = new() { Height = 3, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button _hashCopy = new() { Content = "Copiar", Height = 26, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), IsEnabled = false };
    private readonly Button _hashCompare = new() { Content = "Comparar com…", Height = 26, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 0), IsEnabled = false };
    private readonly TextBox _compareBox = new() { Height = 28, VerticalContentAlignment = VerticalAlignment.Center, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12,
        ToolTip = "Cole aqui o SHA-256 esperado (com ou sem espaços, em maiúsculas ou minúsculas)" };
    private readonly TextBlock _compareResult = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), FontSize = 12 };
    private readonly StackPanel _compareRow = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 6) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button _copyAll = new() { Content = "Copiar informações", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0),
        ToolTip = "Copia versão, máquina, executável e SHA-256 para mandar ao suporte (Ctrl+C)" };
    private readonly DispatcherTimer _copiedTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly StackPanel _headerChips = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
    private readonly StackPanel _bannerHost = new();
    private readonly StackPanel _diagBox = new() { Margin = new Thickness(0, 12, 0, 0) };
    private readonly TabControl _tabs = new();
    private readonly string _dataFolder;
    private readonly AppSettings? _settings;
    private readonly string _role;
    private readonly Func<Task<(string? Version, string? Path)>>? _recheck;
    private readonly Action? _goToSettings;
    private readonly bool _updateConfigured;
    private readonly CancellationTokenSource _cts = new();
    private readonly Button _close;
    private string? _newVersion;
    private string? _newPath;
    private string _hashFull = "";
    private List<DiagSection> _sections = new();
    private Button? _focusFirst;

    public AboutWindow(Window owner, string dataFolder, string? newVersion, string? newPath, AppSettings? settings = null, string role = "",
        Func<Task<(string? Version, string? Path)>>? recheck = null, Action? goToSettings = null)
    {
        _dataFolder = dataFolder;
        _newVersion = newVersion;
        _newPath = newPath;
        _settings = settings;
        _role = role;
        _recheck = recheck;
        _goToSettings = goToSettings;
        _updateConfigured = settings is not null ? !string.IsNullOrWhiteSpace(settings.UpdateFolder) : !string.IsNullOrWhiteSpace(newPath);
        StyleDialog(this, owner, "Sobre", 680);
        // nunca passa da tela (notebook de 768 px): o conteudo rola e os botoes ficam sempre visiveis
        MaxHeight = SystemParameters.WorkArea.Height - 40;

        // ---- cabecalho: icone, nome, versao, instancia, tempo de uso e situacao da versao
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var icon = TryIcon();
        if (icon is not null)
        {
            var img = new Image { Source = icon, Width = 64, Height = 64, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(img, "Ícone do Monitor SVN");
            DockPanel.SetDock(img, Dock.Left);
            head.Children.Add(img);
        }
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = AppInfo.Name, FontSize = 24, FontWeight = FontWeights.SemiBold });
        var verRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        verRow.Children.Add(Chip("v" + AppInfo.Version, "PrimaryBrush", "PrimarySoftBrush", "Versão " + AppInfo.Version));
        var built = new TextBlock { Text = AppInfo.BuiltAt is { } bt ? "compilado em " + bt.ToString("dd/MM/yyyy HH:mm") : "", Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
        built.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        verRow.Children.Add(built);
        titles.Children.Add(verRow);
        titles.Children.Add(_headerChips);
        head.Children.Add(titles);
        RebuildHeaderChips();

        // ---- faixa de atualizacao
        RebuildBanner();

        // ---- aba Informacoes
        var infoApp = NewInfoGrid();
        var appRow = 0;
        Line(infoApp, ref appRow, "Desenvolvedor", AppInfo.Developer);
        Line(infoApp, ref appRow, "Máquina", Environment.MachineName, copy: true);
        if (role.Length > 0) Line(infoApp, ref appRow, "Instância", role);
        Line(infoApp, ref appRow, "Sessão", "aberto há " + AboutInfo.Uptime(DateTime.Now - SessionStart()));

        var infoFiles = NewInfoGrid();
        var fileRow = 0;
        Line(infoFiles, ref fileRow, "Executável", AppInfo.ExePath, copy: true, folder: System.IO.Path.GetDirectoryName(AppInfo.ExePath), mono: true);
        // SHA-256: progresso com percentual, depois o hash em blocos, Copiar e Comparar
        var hashBox = new StackPanel();
        hashBox.Children.Add(_hash);
        hashBox.Children.Add(_hashProgress);
        _hashCopy.Click += (_, _) => { if (CopyText(_hashFull, "SHA-256 copiado.")) Flash(_hashCopy, "Copiar"); };
        _hashCompare.Click += (_, _) =>
        {
            _compareRow.Visibility = _compareRow.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            if (_compareRow.Visibility == Visibility.Visible) _compareBox.Focus();
        };
        _compareBox.TextChanged += (_, _) => UpdateCompare();
        System.Windows.Automation.AutomationProperties.SetName(_hashCopy, "Copiar SHA-256");
        System.Windows.Automation.AutomationProperties.SetName(_hashCompare, "Comparar o SHA-256 com um valor esperado");
        System.Windows.Automation.AutomationProperties.SetName(_compareBox, "SHA-256 esperado");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_compareResult, System.Windows.Automation.AutomationLiveSetting.Polite);
        _compareRow.Children.Add(_compareBox);
        _compareRow.Children.Add(_compareResult);
        UpdateCompare();
        infoFiles.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var hl = FieldLabel("SHA-256");
        hl.Margin = new Thickness(0, 6, 8, 6);
        Place(infoFiles, hl, 0, fileRow);
        hashBox.Margin = new Thickness(0, 6, 0, 6);
        Place(infoFiles, hashBox, 1, fileRow);
        var hashButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 2, 0, 2), VerticalAlignment = VerticalAlignment.Top };
        hashButtons.Children.Add(_hashCompare);
        hashButtons.Children.Add(_hashCopy);
        Place(infoFiles, hashButtons, 2, fileRow);
        fileRow++;
        infoFiles.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumnSpan(_compareRow, 3);
        Place(infoFiles, _compareRow, 0, fileRow);
        fileRow++;
        Line(infoFiles, ref fileRow, "Pasta de dados", _dataFolder, copy: true, folder: _dataFolder, mono: true);
        Line(infoFiles, ref fileRow, "Pasta de logs", AppLog.Folder, copy: true, folder: AppLog.Folder, mono: true);

        var info = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        info.Children.Add(FieldLabel("Aplicativo"));
        info.Children.Add(Card(infoApp, new Thickness(0, 0, 0, 12)));
        info.Children.Add(FieldLabel("Arquivos"));
        info.Children.Add(Card(infoFiles, new Thickness(0)));
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_status, System.Windows.Automation.AutomationLiveSetting.Polite);
        info.Children.Add(_status);

        // ---- aba Diagnostico (preenchida ao abrir, em segundo plano)
        var diagLoading = new TextBlock { Text = "Lendo informações do ambiente…", Margin = new Thickness(0, 12, 0, 0) };
        diagLoading.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _diagBox.Children.Add(diagLoading);

        // ---- aba Atalhos: busca + teclas por tema
        var keys = BuildShortcutsTab();

        _tabs.SetResourceReference(StyleProperty, "PageTabs");
        _tabs.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "PageTab");
        _tabs.Items.Add(new TabItem { Header = "Informações", Content = info });
        _tabs.Items.Add(new TabItem { Header = "Diagnóstico", Content = _diagBox });
        _tabs.Items.Add(new TabItem { Header = "Atalhos", Content = keys });
        _tabs.SelectedIndex = Math.Clamp(s_lastTab, 0, _tabs.Items.Count - 1);
        _tabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.OriginalSource, _tabs)) s_lastTab = _tabs.SelectedIndex; };

        // ---- botoes
        _copyAll.Click += (_, _) =>
        {
            if (CopyText(InfoText(), null)) ShowCopied();
        };
        _copiedTimer.Tick += (_, _) => { _copiedTimer.Stop(); _copyAll.Content = "Copiar informações"; };
        System.Windows.Automation.AutomationProperties.SetName(_copyAll, "Copiar informações do aplicativo");
        _close = CloseButton(this);
        _close.HorizontalAlignment = HorizontalAlignment.Right;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(24, 12, 24, 16) };
        buttons.Children.Add(_copyAll);
        buttons.Children.Add(_close);

        var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 0) };
        panel.Children.Add(head);
        panel.Children.Add(_bannerHost);
        panel.Children.Add(_tabs);
        var scroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(buttons, 1);
        root.Children.Add(scroll);
        root.Children.Add(buttons);
        Content = root;

        KeyDown += (_, e) => { if (e.Key == Key.Escape && !e.Handled) { e.Handled = true; Close(); } };
        PreviewKeyDown += (_, e) =>
        {
            var inText = Keyboard.FocusedElement is TextBox;
            // Ctrl+C copia as informacoes, exceto quando se esta num campo de texto (ai copia o texto selecionado)
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && !inText)
            {
                if (CopyText(InfoText(), null)) ShowCopied();
                e.Handled = true;
            }
            // 1, 2 e 3 trocam de aba (fora dos campos de texto); Ctrl+Tab ja funciona no controle de abas
            else if (!inText && Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.D1 or Key.D2 or Key.D3 or Key.NumPad1 or Key.NumPad2 or Key.NumPad3)
            {
                _tabs.SelectedIndex = e.Key switch { Key.D1 or Key.NumPad1 => 0, Key.D2 or Key.NumPad2 => 1, _ => 2 };
                e.Handled = true;
            }
        };

        Loaded += async (_, _) =>
        {
            (_focusFirst ?? _close).Focus();
            var hash = ShowHashAsync();
            var diag = LoadDiagnosticsAsync();
            await Task.WhenAll(hash, diag);
        };
        Closed += (_, _) => { _cts.Cancel(); _copiedTimer.Stop(); };
    }

    // ------------------------------------------------------------ cabecalho e faixa de atualizacao

    private static DateTime SessionStart()
    {
        try { return Process.GetCurrentProcess().StartTime; }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { return DateTime.Now; }
    }

    private static Border Chip(string text, string fg, string bg, string name)
    {
        var t = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold };
        t.SetResourceReference(TextBlock.ForegroundProperty, fg);
        var b = new Border { Child = t, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        b.SetResourceReference(Border.BackgroundProperty, bg);
        System.Windows.Automation.AutomationProperties.SetName(b, name);
        return b;
    }

    private void RebuildHeaderChips()
    {
        _headerChips.Children.Clear();
        var (text, fg, bg) = _newVersion is not null ? ($"⚠ Nova versão v{_newVersion}", "WarningBrush", "WarningSoftBrush")
            : !_updateConfigured ? ("Sem pasta de atualização", "TextMutedBrush", "NeutralSoftBrush")
            : ("✓ Atualizado", "SuccessBrush", "SuccessSoftBrush");
        _headerChips.Children.Add(Chip(text, fg, bg, "Situação da versão: " + text));
        if (_role.Length > 0) _headerChips.Children.Add(Chip(_role, "TextBrush", "SurfaceAltBrush", "Instância: " + _role));
        _headerChips.Children.Add(Chip("aberto há " + AboutInfo.Uptime(DateTime.Now - SessionStart()), "TextMutedBrush", "SurfaceAltBrush", "Tempo de uso"));
    }

    private void RebuildBanner()
    {
        _bannerHost.Children.Clear();
        _focusFirst = null;
        _bannerHost.Children.Add(BuildUpdateBanner());
    }

    private Border BuildUpdateBanner()
    {
        string title, detail, fg, bg;
        var buttons = new List<Button>();
        if (_newVersion is not null)
        {
            title = $"⚠ Nova versão v{_newVersion} disponível";
            detail = $"1. Feche o app   2. Copie o arquivo novo de {_newPath}   3. Abra de novo. Esta janela só avisa: nada é copiado nem executado por ela.";
            (fg, bg) = ("WarningBrush", "WarningSoftBrush");
            if (_newPath is not null)
            {
                var open = OpenButton(System.IO.Path.GetDirectoryName(_newPath)!, "Abrir pasta", "Abrir a pasta da nova versão");
                _focusFirst = open;
                buttons.Add(open);
                var copy = new Button { Content = "Copiar caminho", Height = 26, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0) };
                var path = _newPath;
                copy.Click += (_, _) => { if (CopyText(path, "Caminho da nova versão copiado.")) Flash(copy, "Copiar caminho"); };
                System.Windows.Automation.AutomationProperties.SetName(copy, "Copiar o caminho da nova versão");
                buttons.Add(copy);
            }
        }
        else if (!_updateConfigured)
        {
            title = "Sem pasta de atualização";
            detail = "Para ser avisado de versão nova, configure a pasta de atualização na aba Configurações.";
            (fg, bg) = ("TextMutedBrush", "NeutralSoftBrush");
            if (_goToSettings is not null)
            {
                var go = new Button { Content = "Ir para Configurações", Height = 26, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0) };
                go.Click += (_, _) => { _goToSettings(); Close(); };
                System.Windows.Automation.AutomationProperties.SetName(go, "Ir para as Configurações");
                buttons.Add(go);
            }
        }
        else
        {
            title = "✓ Você está na versão mais recente";
            detail = "Nenhuma versão mais nova encontrada na pasta de atualização.";
            (fg, bg) = ("SuccessBrush", "SuccessSoftBrush");
        }
        if (_recheck is not null && _updateConfigured)
        {
            var again = new Button { Content = "Verificar de novo", Height = 26, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0) };
            again.Click += async (_, _) => await RecheckAsync(again);
            System.Windows.Automation.AutomationProperties.SetName(again, "Verificar de novo se há versão nova");
            again.ToolTip = "Relê a pasta de atualização (só leitura)";
            buttons.Add(again);
        }
        var t = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold };
        t.SetResourceReference(TextBlock.ForegroundProperty, fg);
        var d = new TextBlock { Text = detail, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), FontSize = 12 };
        d.SetResourceReference(TextBlock.ForegroundProperty, fg);
        var stack = new StackPanel();
        stack.Children.Add(t);
        stack.Children.Add(d);
        if (buttons.Count > 0)
        {
            var row = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var b in buttons) { b.Margin = new Thickness(0, 0, 8, 0); row.Children.Add(b); }
            stack.Children.Add(row);
        }
        var box = new Border { Child = stack, CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 4) };
        box.SetResourceReference(Border.BackgroundProperty, bg);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(box, System.Windows.Automation.AutomationLiveSetting.Polite);
        System.Windows.Automation.AutomationProperties.SetName(box, "Atualização: " + title + ". " + detail);
        return box;
    }

    private async Task RecheckAsync(Button button)
    {
        if (_recheck is null) return;
        button.IsEnabled = false;
        button.Content = "Verificando…";
        try
        {
            var (version, path) = await _recheck();
            _newVersion = version;
            _newPath = path;
            RebuildHeaderChips();
            RebuildBanner();
            _status.Text = $"Verificado às {DateTime.Now:HH:mm}: " + (version is null ? "nenhuma versão mais nova." : $"há a versão v{version}.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            button.IsEnabled = true;
            button.Content = "Verificar de novo";
            _status.Text = "Não foi possível verificar: " + ex.Message;
        }
    }

    // ------------------------------------------------------------ aba Informacoes

    private static Grid NewInfoGrid()
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        return g;
    }

    /// <summary>Linha da grade de informacoes: rotulo, valor (caminho longo cortado no meio, texto inteiro no tooltip) e botoes Copiar / Abrir.</summary>
    private void Line(Grid grid, ref int row, string label, string value, bool copy = false, string? folder = null, bool mono = false)
    {
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var l = FieldLabel(label);
        l.Margin = new Thickness(0, 6, 8, 6);
        Place(grid, l, 0, row);
        var v = new TextBlock { Text = mono ? AboutInfo.MiddleTrim(value, 52) : value, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 0, 6), ToolTip = value };
        if (mono) { v.FontFamily = new System.Windows.Media.FontFamily("Consolas"); v.FontSize = 12; }
        Place(grid, v, 1, row);
        if (copy || folder is not null)
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 2, 0, 2) };
            if (copy)
            {
                var c = new Button { Content = "Copiar", Height = 26, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 0) };
                System.Windows.Automation.AutomationProperties.SetName(c, "Copiar " + label);
                var captured = value;
                c.Click += (_, _) => { if (CopyText(captured, label + " copiado.")) Flash(c, "Copiar"); };
                actions.Children.Add(c);
            }
            if (folder is not null) actions.Children.Add(OpenButton(folder, "Abrir", "Abrir a pasta: " + label));
            Place(grid, actions, 2, row);
        }
        row++;
    }

    private void UpdateCompare()
    {
        var result = AboutInfo.CompareHash(_compareBox.Text, _hashFull);
        var (text, brush) = result switch
        {
            HashMatch.Match => ("✓ Confere: é o mesmo arquivo.", "SuccessBrush"),
            HashMatch.Partial => ($"Confere até aqui ({AboutInfo.NormalizeHash(_compareBox.Text).Length} de 64 caracteres). Cole o valor inteiro.", "WarningBrush"),
            HashMatch.Differs => (_hashFull.Length == 0 ? "Aguarde o cálculo terminar." : "✗ Não confere: o arquivo é diferente do esperado.", "DangerBrush"),
            _ => ("Cole o SHA-256 esperado (do e-mail ou do relatório de publicação).", "TextMutedBrush"),
        };
        _compareResult.Text = text;
        _compareResult.SetResourceReference(TextBlock.ForegroundProperty, brush);
    }

    private async Task ShowHashAsync()
    {
        var path = AppInfo.ExePath;
        try
        {
            if (!File.Exists(path)) { _hash.Text = "—"; return; }
            await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, useAsync: true);
            using var sha = SHA256.Create();
            var buf = new byte[1 << 20];
            long total = Math.Max(1, fs.Length), read = 0;
            var lastPct = -1;
            int n;
            while ((n = await fs.ReadAsync(buf, _cts.Token)) > 0)
            {
                sha.TransformBlock(buf, 0, n, null, 0);
                read += n;
                var pct = (int)(read * 100 / total);
                if (pct != lastPct) { lastPct = pct; _hashProgress.Value = pct; _hash.Text = $"calculando… {pct} %"; }
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            _hashFull = Convert.ToHexString(sha.Hash!);
            _hash.Text = AboutInfo.GroupHash(_hashFull);
            _hash.ToolTip = _hashFull;
            _hashCopy.IsEnabled = _hashCompare.IsEnabled = true;
            UpdateCompare();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _hash.Text = "não foi possível ler o executável"; }
        finally { _hashProgress.Visibility = Visibility.Collapsed; }
    }

    // ------------------------------------------------------------ aba Diagnostico

    private async Task LoadDiagnosticsAsync()
    {
        try
        {
            var ct = _cts.Token;
            var settings = _settings;
            var dataFolder = _dataFolder;
            var role = _role;
            var sections = await Task.Run(async () =>
            {
                var list = new List<DiagSection>
                {
                    new("Ambiente", new (string, string)[]
                    {
                        (".NET", System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription),
                        ("Windows", System.Runtime.InteropServices.RuntimeInformation.OSDescription),
                        ("Máquina", Environment.MachineName),
                    }),
                };
                if (settings is not null)
                {
                    var svnVersion = "não encontrado";
                    try
                    {
                        var (code, output, _) = await ProcessRunner.RunAsync(string.IsNullOrWhiteSpace(settings.SvnExecutable) ? "svn" : settings.SvnExecutable, new[] { "--version", "--quiet" }, TimeSpan.FromSeconds(5), ct);
                        if (code == 0 && output.Trim().Length > 0) svnVersion = output.Trim();
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) { /* sem svn no PATH: fica "não encontrado" */ }
                    list.Add(new("Cliente SVN", new (string, string)[] { ("Executável", string.IsNullOrWhiteSpace(settings.SvnExecutable) ? "svn" : settings.SvnExecutable), ("Versão", svnVersion) }));
                    list.Add(new("Configuração", new (string, string)[]
                    {
                        ("Repositório SVN", AboutInfo.Redact(settings.SvnUrl)),
                        ("Jenkins", AboutInfo.Redact(settings.JenkinsUrl)),
                        ("Pasta de atualização", string.IsNullOrWhiteSpace(settings.UpdateFolder) ? "—" : settings.UpdateFolder),
                        ("Diretórios monitorados", settings.Directories.Count.ToString()),
                        ("Intervalo da varredura", settings.ScanIntervalMinutes + " min"),
                        ("Instância", role.Length > 0 ? role : "—"),
                    }));
                }
                list.Add(new("Pastas", new (string, string)[]
                {
                    ("Dados", AboutInfo.FolderSummary(dataFolder)),
                    ("Logs", AboutInfo.FolderSummary(AppLog.Folder, "*.log")),
                }));
                return list;
            }, ct);
            sections.Insert(1, new DiagSection("Tela", new (string, string)[]
            {
                ("Resolução", $"{SystemParameters.PrimaryScreenWidth:0} × {SystemParameters.PrimaryScreenHeight:0}"),
                ("Tamanho da interface", UiKit.Scale.ToString("P0")),
            }));
            _sections = sections;
            ShowDiagnostics();
        }
        catch (OperationCanceledException) { }
    }

    private void ShowDiagnostics()
    {
        _diagBox.Children.Clear();
        var copy = new Button { Content = "Copiar diagnóstico", Height = 30, Padding = new Thickness(14, 0, 14, 0), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8),
            ToolTip = "Copia estas informações (sem senhas) para mandar ao suporte" };
        copy.SetResourceReference(StyleProperty, "PrimaryButton");
        copy.Click += (_, _) => { if (CopyText(DiagnosticText(), "Diagnóstico copiado.")) Flash(copy, "Copiar diagnóstico"); };
        System.Windows.Automation.AutomationProperties.SetName(copy, "Copiar o diagnóstico");
        _diagBox.Children.Add(copy);
        var note = new TextBlock { Text = "Só leitura. Senhas nunca aparecem; usuário e senha embutidos em URLs são removidos.", FontSize = 12, Margin = new Thickness(0, 0, 0, 6), TextWrapping = TextWrapping.Wrap };
        note.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _diagBox.Children.Add(note);
        foreach (var section in _sections)
        {
            var grid = NewInfoGrid();
            var row = 0;
            foreach (var (label, value) in section.Lines)
                Line(grid, ref row, label, value, copy: value.Length > 1 && value != "—", mono: value.Length > 40);
            _diagBox.Children.Add(FieldLabel(section.Title));
            _diagBox.Children.Add(Card(grid, new Thickness(0, 0, 0, 12)));
        }
    }

    private string DiagnosticText() => AboutInfo.DiagnosticText(_sections, AppInfo.Version, Environment.MachineName, DateTime.Now);

    // ------------------------------------------------------------ aba Atalhos

    private StackPanel BuildShortcutsTab()
    {
        var all = new List<(string Group, string Gesture, string What)>();
        foreach (var group in AboutInfo.GroupOrder)
            foreach (var (gesture, what) in Shortcuts.Help.Where(h => AboutInfo.GroupOf(h.Gesture) == group))
                all.Add((group, gesture, what));
        foreach (var (window, gesture, what) in AboutInfo.OtherWindows) all.Add((window, gesture, what));

        var search = new TextBox { Height = 30, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Filtra os atalhos pelo nome da tecla, pelo que fazem ou pela janela. Esc limpa." };
        System.Windows.Automation.AutomationProperties.SetName(search, "Buscar atalho");
        var count = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        count.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(count, System.Windows.Automation.AutomationLiveSetting.Polite);
        var copyList = new Button { Content = "Copiar lista", Height = 30, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(10, 0, 0, 0), ToolTip = "Copia os atalhos mostrados, um por linha" };
        System.Windows.Automation.AutomationProperties.SetName(copyList, "Copiar a lista de atalhos");
        var keysList = new StackPanel();
        List<(string Group, string Gesture, string What)> shown = all;

        void FillKeys()
        {
            keysList.Children.Clear();
            var q = search.Text.Trim();
            shown = all.Where(a => q.Length == 0 || a.Gesture.Contains(q, StringComparison.OrdinalIgnoreCase) || a.What.Contains(q, StringComparison.OrdinalIgnoreCase) || a.Group.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
            count.Text = q.Length == 0 ? $"{all.Count} atalhos" : $"{shown.Count} de {all.Count}";
            string? current = null;
            foreach (var (group, gesture, what) in shown)
            {
                if (group != current)
                {
                    current = group;
                    var h = new TextBlock { Text = group, FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, keysList.Children.Count == 0 ? 0 : 12, 0, 2) };
                    h.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryBrush");
                    keysList.Children.Add(h);
                }
                var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var chips = new WrapPanel();
                foreach (var part in gesture.Split(" / ", StringSplitOptions.RemoveEmptyEntries))
                    chips.Children.Add(KeyChip(part));
                Place(row, chips, 0, 0);
                Place(row, new TextBlock { Text = what, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }, 1, 0);
                keysList.Children.Add(row);
            }
            if (shown.Count == 0)
            {
                var none = new TextBlock { Text = "Nenhum atalho com esse texto.", Margin = new Thickness(0, 8, 0, 0) };
                none.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                keysList.Children.Add(none);
            }
            copyList.IsEnabled = shown.Count > 0;
        }
        search.TextChanged += (_, _) => FillKeys();
        search.KeyDown += (_, e) => { if (e.Key == Key.Escape && search.Text.Length > 0) { search.Clear(); e.Handled = true; } };
        copyList.Click += (_, _) =>
        {
            var text = string.Join(Environment.NewLine, shown.Select(s => $"{s.Group}\t{s.Gesture}\t{s.What}"));
            if (CopyText(text, $"{shown.Count} atalhos copiados.")) Flash(copyList, "Copiar lista");
        };
        FillKeys();

        var bar = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(copyList, Dock.Right);
        DockPanel.SetDock(count, Dock.Right);
        bar.Children.Add(copyList);
        bar.Children.Add(count);
        bar.Children.Add(search);
        var keys = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        keys.Children.Add(bar);
        keys.Children.Add(Card(keysList, new Thickness(0, 10, 0, 0)));
        return keys;
    }

    private static Border KeyChip(string key)
    {
        var t = new TextBlock { Text = key, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12, FontWeight = FontWeights.SemiBold };
        var b = new Border { Child = t, CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(0, 0, 6, 2), BorderThickness = new Thickness(1) };
        b.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
        b.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");
        return b;
    }

    // ------------------------------------------------------------ copiar, abrir, icone

    private string InfoText() =>
        $"{AppInfo.Name} v{AppInfo.Version}{Environment.NewLine}Compilado em: {AppInfo.BuiltAt:dd/MM/yyyy HH:mm}{Environment.NewLine}" +
        $"Máquina: {Environment.MachineName}{Environment.NewLine}Executável: {AppInfo.ExePath}{Environment.NewLine}SHA-256: {(_hashFull.Length > 0 ? _hashFull : _hash.Text)}{Environment.NewLine}" +
        $"Dados: {_dataFolder}{Environment.NewLine}Logs: {AppLog.Folder}";

    /// <summary>Copia para a area de transferencia; com <paramref name="message"/> avisa no status. Devolve false se nao conseguiu.</summary>
    private bool CopyText(string text, string? message)
    {
        try
        {
            Clipboard.SetText(text);
            if (message is not null) _status.Text = message;
            return true;
        }
        catch (System.Runtime.InteropServices.COMException) { _status.Text = "Não foi possível acessar a área de transferência."; return false; }
    }

    /// <summary>O botao vira "✓ Copiado" por 2 segundos e volta ao texto de antes.</summary>
    private static void Flash(Button b, string original)
    {
        b.Content = "✓ Copiado";
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) => { timer.Stop(); b.Content = original; };
        timer.Start();
    }

    private void ShowCopied()
    {
        _copyAll.Content = "✓ Copiado";
        _copiedTimer.Stop();
        _copiedTimer.Start();
    }

    private static BitmapSource? TryIcon()
    {
        try
        {
            using var ico = System.Drawing.Icon.ExtractAssociatedIcon(AppInfo.ExePath);
            return ico is null ? null : Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        }
        catch (Exception ex) when (ex is ArgumentException or IOException) { return null; }
    }

    private Button OpenButton(string folder, string text, string name)
    {
        var icon = new TextBlock { Text = "", FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets"), FontSize = 12, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, label } };
        var b = new Button { Content = content, Height = 26, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0) };
        System.Windows.Automation.AutomationProperties.SetName(b, name);
        b.ToolTip = folder;
        b.Click += (_, _) =>
        {
            try
            {
                if (!Directory.Exists(folder)) { _status.Text = "A pasta ainda não existe: " + folder; return; }
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                _status.Text = "Não foi possível abrir a pasta: " + ex.Message;
            }
        };
        return b;
    }
}
