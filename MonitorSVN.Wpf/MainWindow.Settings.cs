using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using MonitorSVN.Services;

namespace MonitorSVN;

/// <summary>
/// Aba Configuracoes: indice lateral que acompanha a rolagem, busca, barra Salvar/Descartar com "alterado",
/// validacao ao digitar, selos de teste (hora e tempo, "Testar tudo"), listas com contagem e edicao e atalhos.
/// Nada aqui muda o que o app le ou grava: so mostra e organiza o que ja existia.
/// </summary>
public partial class MainWindow
{
    private Dictionary<TextBlock, (TextBlock Badge, string Ok)> _badges = new();
    private readonly Dictionary<TextBlock, (SettingsSection Section, string Name)> _testMeta = new();
    private readonly Dictionary<TextBlock, (bool Ok, DateTime At, TimeSpan Elapsed, string Sig)> _testInfo = new();
    private readonly Dictionary<TextBlock, System.Diagnostics.Stopwatch> _testWatch = new();
    private readonly List<(TextBox Box, TextBlock Err, SettingsSection Section, Func<string, Task<string?>> Check)> _fields = new();
    private readonly Dictionary<SettingsSection, TextBlock> _navTitle = new();
    private readonly Dictionary<SettingsSection, TextBlock> _navState = new();

    private bool _loadingSettings;
    private SettingsForm? _savedForm;
    private SettingsSection? _currentSection;
    private List<string> _unreachableTargets = [];
    private int _reachGen;
    private CancellationTokenSource? _testCts;
    private int _testsRunning;

    private static readonly SettingsSection[] StaleAware = [SettingsSection.Svn, SettingsSection.Jenkins, SettingsSection.Pastas];

    private FrameworkElement Card(SettingsSection s) => (FrameworkElement)FindName("sec" + s);
    private Button NavBtn(SettingsSection s) => (Button)FindName("navSec" + s);

    private void InitSettingsUx()
    {
        _badges = new()
        {
            [txtSvnTest] = (badgeSvn, "Conectado"),
            [txtJenkinsTest] = (badgeJenkins, "Conectado"),
            [txtFoldersTest] = (badgePastas, "Acessíveis"),
            [txtMySqlTest] = (badgeMySql, "MySQL conectado"),
            [txtDiarioTest] = (badgeDiario, "Diário conectado"),
        };
        _testMeta[txtSvnTest] = (SettingsSection.Svn, "SVN");
        _testMeta[txtJenkinsTest] = (SettingsSection.Jenkins, "Jenkins");
        _testMeta[txtFoldersTest] = (SettingsSection.Pastas, "Pastas");
        _testMeta[txtMySqlTest] = (SettingsSection.Ddl, "MySQL");
        _testMeta[txtDiarioTest] = (SettingsSection.Ddl, "Diário");
        foreach (var t in _badges.Keys) ShowIdleBadge(t);
        SetBadge(badgeTempos, "✓ Válido", "SuccessBrush", "SuccessSoftBrush");
        SetBadge(badgeCopia, "", "TextMutedBrush", "NeutralSoftBrush");

        Hook(txtSvnUrl, errSvnUrl, SettingsSection.Svn, v => Task.FromResult(SettingsValidation.Url(v)));
        Hook(txtBuildUrl, errBuildUrl, SettingsSection.Jenkins, v => Task.FromResult(SettingsValidation.Url(v)));
        Hook(txtJenkinsUrl, errJenkinsUrl, SettingsSection.Jenkins, v => Task.FromResult(SettingsValidation.Url(v)));
        Hook(txtScanMinutes, errScan, SettingsSection.Tempos, v => Task.FromResult(SettingsValidation.Minutes(v)));
        Hook(txtSlowMinutes, errSlow, SettingsSection.Tempos, v => Task.FromResult(SettingsValidation.Minutes(v)));
        Hook(txtRoot, errRoot, SettingsSection.Pastas, FolderError);
        Hook(txtControl, errControl, SettingsSection.Pastas, FolderError);
        Hook(txtUpdate, errUpdate, SettingsSection.Pastas, FolderError);

        // indice: titulo + estado (✓ ✗ ● ⚠) de cada secao
        foreach (var s in SettingsView.Sections)
        {
            var title = new TextBlock { Text = SettingsView.Title(s) };
            var state = new TextBlock { Margin = new Thickness(8, 0, 0, 0), FontSize = 12.5, FontWeight = FontWeights.SemiBold };
            NavBtn(s).Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { title, state } };
            _navTitle[s] = title;
            _navState[s] = state;
        }

        // campos que so tinham o rotulo ao lado: nome para leitor de tela
        foreach (var (el, name) in new (DependencyObject, string)[]
                 {
                     (txtSvnUrl, "URL do repositório SVN"), (txtUser, "Usuário do Jenkins"), (pwdPassword, "Senha ou token de API do Jenkins"),
                     (txtBuildUrl, "URL de disparo do build"), (txtJenkinsUrl, "URL raiz do Jenkins"), (txtRoot, "Pasta raiz de geração"),
                     (txtControl, "Pasta de controle"), (txtUpdate, "Pasta de atualização"), (txtScanMinutes, "Verificar o SVN a cada, em minutos"),
                     (txtSlowMinutes, "Avisar se um build passar de, em minutos"), (lstIgnored, "Usuários ignorados"),
                     (lstExtraTargets, "Destinos de cópia extras"), (lstIgnoredCopies, "Regras de cópia ignorada"),
                 })
            System.Windows.Automation.AutomationProperties.SetName(el, name);

        // controles que mudam o "alterado"
        foreach (var tb in new[] { txtUser }) tb.TextChanged += (_, _) => RefreshSettingsState();
        pwdPassword.PasswordChanged += (_, _) => RefreshSettingsState();
        foreach (var cb in new[] { chkRemember, chkAutoClose, chkDdlWatch })
        {
            cb.Checked += (_, _) => RefreshSettingsState();
            cb.Unchecked += (_, _) => RefreshSettingsState();
        }
        txtSettingsSearch.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && txtSettingsSearch.Text.Length > 0) { txtSettingsSearch.Clear(); e.Handled = true; }
        };
        leftScroll.SizeChanged += (_, _) => ApplyNavLayout();
    }

    /// <summary>Liga as listas (criadas depois do InitializeComponent): contagem, Delete, duplo clique para editar e checagem dos destinos.</summary>
    private void InitSettingsLists()
    {
        foreach (var c in new INotifyCollectionChanged[] { _dirs, _ignored, _extraTargets, _ignoredCopies })
            c.CollectionChanged += (_, _) => RefreshSettingsState();
        _extraTargets.CollectionChanged += (_, _) => _ = RefreshTargetsReachAsync();
        Loaded += (_, _) => _ = RefreshTargetsReachAsync();

        ListEditing(lstDirs, _dirs, () => BtnDelDir_Click(lstDirs, new RoutedEventArgs()), "Editar diretório/versão", "Path:",
            t => SvnLogParser.NormalizeDir(t, txtSvnUrl.Text));
        ListEditing(lstIgnored, _ignored, () => BtnDelUser_Click(lstIgnored, new RoutedEventArgs()), "Editar usuário ignorado", "Usuário:", t => t);
        ListEditing(lstExtraTargets, _extraTargets, () => BtnDelTarget_Click(lstExtraTargets, new RoutedEventArgs()), "Editar destino de cópia", "Pasta de rede:",
            t =>
            {
                var (value, error) = CopyRules.NormalizeExtraTarget(t, _extraTargets.Where(x => x != (lstExtraTargets.SelectedItem as string)).Concat(CopyRules.DefaultTargetRoots));
                if (value is null) MessageDialog.Info(this, "Destino de cópia", error!);
                return value;
            });
        ListEditing(lstIgnoredCopies, _ignoredCopies, () => BtnDelIgnoredCopy_Click(lstIgnoredCopies, new RoutedEventArgs()), "Editar regra de cópia ignorada", "Trecho = rótulo:",
            t =>
            {
                if (CopyIgnore.Parse(t) is { } rule) return CopyIgnore.Format(rule);
                MessageDialog.Info(this, "Ignorar cópia", "Use só números separados por ponto, como 74.150.100 ou 40.05, e se quiser um rótulo depois do =.");
                return null;
            });

        tabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.OriginalSource, tabs)) RefreshSettingsState(); };
    }

    private void ListEditing(ListBox list, ObservableCollection<string> items, Action remove, string title, string caption, Func<string, string?> normalize)
    {
        list.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Delete || list.SelectedItem is null) return;
            e.Handled = true;
            remove();
        };
        list.MouseDoubleClick += (_, e) =>
        {
            if (e.OriginalSource is not DependencyObject d || ItemsControl.ContainerFromElement(list, d) is not ListBoxItem) return;
            if (list.SelectedItem is not string cur) return;
            var text = InputDialog.Prompt(this, title, caption, cur);
            if (text is null || text == cur) return;
            var n = normalize(text);
            if (n is null) return;
            if (SettingsView.IsDuplicate(items.Where(x => x != cur), n)) { MessageDialog.Info(this, "Monitor SVN", "Esse item já está na lista."); return; }
            items[items.IndexOf(cur)] = n;
            SaveAll();
        };
    }

    // ------------------------------------------------------------ campos e validacao ao digitar

    private void Hook(TextBox box, TextBlock err, SettingsSection section, Func<string, Task<string?>> check)
    {
        _fields.Add((box, err, section, check));
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        timer.Tick += async (_, _) => { timer.Stop(); await ValidateField(box, err, check); };
        box.TextChanged += (_, _) =>
        {
            ShowFieldError(box, err, null);
            if (_loadingSettings) return;
            timer.Stop();
            timer.Start();
            RefreshSettingsState();
        };
        box.LostFocus += async (_, _) =>
        {
            timer.Stop();
            if (!_loadingSettings) await ValidateField(box, err, check);
        };
    }

    private async Task<string?> ValidateField(TextBox box, TextBlock err, Func<string, Task<string?>> check)
    {
        var text = box.Text;
        string? msg;
        try { msg = await check(text); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { msg = null; }
        if (box.Text == text)
        {
            ShowFieldError(box, err, msg);
            RefreshSettingsState();
        }
        return msg;
    }

    private static void ShowFieldError(TextBox box, TextBlock err, string? msg)
    {
        err.Text = msg is null ? "" : "⚠ " + msg;
        err.Visibility = msg is null ? Visibility.Collapsed : Visibility.Visible;
        if (msg is null) box.ClearValue(Control.BorderBrushProperty);
        else box.SetResourceReference(Control.BorderBrushProperty, "DangerBrush");
        System.Windows.Automation.AutomationProperties.SetHelpText(box, msg ?? "");
    }

    /// <summary>Confere todos os campos de uma vez; devolve o primeiro com erro (ou null).</summary>
    private async Task<TextBox?> ValidateAllAsync()
    {
        TextBox? first = null;
        foreach (var f in _fields)
        {
            var msg = await ValidateField(f.Box, f.Err, f.Check);
            if (msg is not null && first is null) first = f.Box;
        }
        return first;
    }

    /// <summary>Pasta vazia e aceita; senao precisa existir (consulta com limite de tempo, pois pode ser de rede).</summary>
    private static async Task<string?> FolderError(string text)
    {
        var t = text.Trim();
        if (t.Length == 0) return null;
        var check = Task.Run(() => Directory.Exists(t));
        var done = await Task.WhenAny(check, Task.Delay(TimeSpan.FromSeconds(4)));
        if (done != check) return "Sem resposta da pasta (rede lenta ou fora do ar).";
        return check.Result ? null : "Pasta não encontrada ou sem acesso.";
    }

    // ------------------------------------------------------------ alterado / salvo

    private string CurrentPassword() => tglShowPassword.IsChecked == true ? txtPasswordPlain.Text : pwdPassword.Password;

    private SettingsForm ReadForm() => new(
        txtSvnUrl.Text, _dirs.ToList(), _ignored.ToList(), txtUser.Text, CurrentPassword(), chkRemember.IsChecked == true,
        txtBuildUrl.Text, txtJenkinsUrl.Text, txtRoot.Text, txtControl.Text, txtUpdate.Text,
        txtScanMinutes.Text, txtSlowMinutes.Text, chkAutoClose.IsChecked == true,
        _extraTargets.ToList(), _ignoredCopies.ToList(), chkDdlWatch.IsChecked == true);

    /// <summary>Chamado ao carregar e depois de cada gravacao: o que esta na tela passa a ser "o salvo".</summary>
    private void MarkSettingsSaved()
    {
        _savedForm = ReadForm();
        RefreshSettingsState();
    }

    private void RefreshSettingsState()
    {
        if (_savedForm is null || _loadingSettings) return;
        var now = ReadForm();
        var changed = SettingsView.ChangedSections(_savedForm, now);
        var invalidBySection = _fields.Where(f => f.Err.Visibility == Visibility.Visible).GroupBy(f => f.Section).ToDictionary(g => g.Key, g => g.Count());
        var invalid = invalidBySection.Values.Sum();

        txtSettingsState.Text = SettingsView.StateText(changed.Count, invalid);
        txtSettingsState.SetResourceReference(TextBlock.ForegroundProperty,
            invalid > 0 ? "DangerBrush" : changed.Count > 0 ? "WarningBrush" : "SuccessBrush");
        btnSaveSettings.IsEnabled = changed.Count > 0 || invalid > 0;
        btnDiscardSettings.IsEnabled = EditableChanges(_savedForm, now);

        // selos dos testes: "Alterado desde o teste" quando o campo mudou depois
        foreach (var t in _testInfo.Keys.ToList()) ApplyBadge(t, now);
        UpdateHealth(now);

        foreach (var s in SettingsView.Sections)
        {
            Card(s).SetResourceReference(Border.BorderBrushProperty, changed.Contains(s) ? "PrimaryBrush" : "BorderBrush");
            var (glyph, brush) = SectionState(s, changed, invalidBySection, now);
            _navState[s].Text = glyph;
            NavBtn(s).ToolTip = glyph switch { "⚠" => "Tem campo inválido", "●" => "Alterada, ainda não salva", "✗" => "O último teste falhou", "✓" => "Testada sem problemas", _ => null };
            _navState[s].SetResourceReference(TextBlock.ForegroundProperty, brush);
        }

        // Tempos e Copia nao tem teste de rede: o selo mostra se esta valido / quantos itens
        var temposBad = invalidBySection.ContainsKey(SettingsSection.Tempos);
        SetBadge(badgeTempos, temposBad ? "⚠ Inválido" : "✓ Válido", temposBad ? "DangerBrush" : "SuccessBrush", temposBad ? "DangerSoftBrush" : "SuccessSoftBrush");
        txtScanPreview.Text = SettingsView.NextScans(txtScanMinutes.Text, DateTime.Now);
        var copiaText = $"{_extraTargets.Count} destino{(_extraTargets.Count == 1 ? "" : "s")} · {_ignoredCopies.Count} regra{(_ignoredCopies.Count == 1 ? "" : "s")}";
        if (_unreachableTargets.Count > 0) SetBadge(badgeCopia, $"⚠ {_unreachableTargets.Count} sem acesso", "WarningBrush", "WarningSoftBrush");
        else SetBadge(badgeCopia, copiaText, "TextMutedBrush", "NeutralSoftBrush");

        cntDirs.Text = ListCount(_dirs.Count, "diretório", "diretórios");
        cntIgnored.Text = ListCount(_ignored.Count, "usuário ignorado", "usuários ignorados");
        cntTargets.Text = ListCount(_extraTargets.Count, "destino extra", "destinos extras");
        cntIgnCopies.Text = ListCount(_ignoredCopies.Count, "regra", "regras");

        txtDdlSummary.Text = SettingsView.DdlSummary(_settings.MySqlHost, _settings.MySqlPort, _settings.MySqlDatabase,
            _settings.DiarioHost, _settings.DiarioPort, _settings.DiarioDatabase, _settings.DiarioVersion);
    }

    // Descartar so mexe nos campos de texto/caixas; mudanca so de lista ja foi gravada na hora e nao e "descartavel".
    private static bool EditableChanges(SettingsForm a, SettingsForm b)
    {
        static SettingsForm NoLists(SettingsForm f) => f with { Dirs = [], IgnoredUsers = [], ExtraTargets = [], IgnoredCopies = [] };
        return SettingsView.ChangedSections(NoLists(a), NoLists(b)).Count > 0;
    }

    private static string ListCount(int n, string singular, string plural) =>
        SettingsView.CountText(n, singular, plural) + (n == 0 ? " — use Incluir" : "");

    private (string Glyph, string Brush) SectionState(SettingsSection s, IReadOnlyList<SettingsSection> changed, Dictionary<SettingsSection, int> invalid, SettingsForm now)
    {
        if (invalid.ContainsKey(s)) return ("⚠", "DangerBrush");
        if (changed.Contains(s)) return ("●", "WarningBrush");
        var infos = _testInfo.Where(kv => _testMeta[kv.Key].Section == s && !IsStale(kv.Key, now)).Select(kv => kv.Value).ToList();
        if (infos.Any(i => !i.Ok)) return ("✗", "DangerBrush");
        if (infos.Count > 0) return ("✓", "SuccessBrush");
        return ("", "TextMutedBrush");
    }

    // ------------------------------------------------------------ selos dos testes

    private void SetBadge(TextBlock badge, string text, string fg, string bg)
    {
        badge.Text = text;
        badge.SetResourceReference(TextBlock.ForegroundProperty, fg);
        if (badge.Parent is Border b)
        {
            b.SetResourceReference(Border.BackgroundProperty, bg);
            b.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private void ShowIdleBadge(TextBlock target)
    {
        var badge = _badges[target].Badge;
        var text = ReferenceEquals(badge, badgeMySql) ? "MySQL: não testado" : ReferenceEquals(badge, badgeDiario) ? "Diário: não testado" : "Não testado";
        SetBadge(badge, text, "TextMutedBrush", "NeutralSoftBrush");
    }

    private bool IsStale(TextBlock target, SettingsForm now) =>
        _testInfo.TryGetValue(target, out var info) && StaleAware.Contains(_testMeta[target].Section) &&
        SettingsView.Signature(_testMeta[target].Section, now) != info.Sig;

    private void ApplyBadge(TextBlock target, SettingsForm now)
    {
        if (!_badges.TryGetValue(target, out var m) || !_testInfo.TryGetValue(target, out var info)) return;
        if (IsStale(target, now)) SetBadge(m.Badge, SettingsView.StaleBadge, "WarningBrush", "WarningSoftBrush");
        else if (info.Ok) SetBadge(m.Badge, SettingsView.BadgeText("✓ " + m.Ok, info.At, info.Elapsed), "SuccessBrush", "SuccessSoftBrush");
        else SetBadge(m.Badge, SettingsView.BadgeText("✗ Falhou", info.At, info.Elapsed), "DangerBrush", "DangerSoftBrush");
    }

    /// <summary>Chamado por ShowTest: guarda o resultado (hora, tempo e o que estava na tela) e atualiza o selo.</summary>
    private void UpdateBadge(TextBlock target, ConnectionTestResult r)
    {
        if (!_badges.ContainsKey(target)) return;
        var elapsed = _testWatch.TryGetValue(target, out var sw) ? sw.Elapsed : TimeSpan.Zero;
        var now = ReadForm();
        _testInfo[target] = (r.Ok, DateTime.Now, elapsed, SettingsView.Signature(_testMeta[target].Section, now));
        ApplyBadge(target, now);
        RefreshSettingsState();
    }

    private List<SettingsView.TestOutcome> Outcomes(SettingsForm now) => _testMeta
        .OrderBy(kv => kv.Value.Section).ThenBy(kv => kv.Value.Name == "Diário")
        .Select(kv => new SettingsView.TestOutcome(kv.Value.Name, kv.Value.Section,
            _testInfo.TryGetValue(kv.Key, out var i) && !IsStale(kv.Key, now) ? i.Ok : null))
        .ToList();

    private void UpdateHealth(SettingsForm now)
    {
        var o = Outcomes(now);
        txtHealth.Text = SettingsView.HealthSummary(o);
        var failed = SettingsView.FirstFailed(o) is not null;
        txtHealth.SetResourceReference(TextBlock.ForegroundProperty, failed ? "DangerBrush" : o.Any(x => x.Ok == true) ? "SuccessBrush" : "TextMutedBrush");
        txtHealth.Cursor = failed ? Cursors.Hand : Cursors.Arrow;
    }

    private void TxtHealth_Click(object sender, MouseButtonEventArgs e)
    {
        if (SettingsView.FirstFailed(Outcomes(ReadForm())) is { } s) GoToSection(s);
    }

    // ------------------------------------------------------------ testes: cancelar e "Testar tudo"

    private CancellationTokenSource BeginTests()
    {
        _testCts ??= new CancellationTokenSource();
        _testsRunning++;
        progTests.Visibility = Visibility.Visible;
        btnCancelTests.Visibility = Visibility.Visible;
        return _testCts;
    }

    private void EndTests()
    {
        if (--_testsRunning > 0) return;
        _testCts?.Dispose();
        _testCts = null;
        progTests.Visibility = Visibility.Collapsed;
        btnCancelTests.Visibility = Visibility.Collapsed;
        btnTestAll.IsEnabled = true;
    }

    private void BtnCancelTests_Click(object sender, RoutedEventArgs e) => _testCts?.Cancel();

    private async void BtnTestAll_Click(object sender, RoutedEventArgs e) =>
        await SafeAsync(RunAllTestsAsync, "Testar tudo");

    private async Task RunAllTestsAsync()
    {
        if (await ValidateAllAsync() is { } bad)
        {
            bad.BringIntoView();
            bad.Focus();
            lblInfo.Text = "Corrija os campos marcados antes de testar.";
            return;
        }
        btnTestAll.IsEnabled = false;
        var token = BeginTests();   // segura o cancelamento durante toda a sequencia
        try
        {
            var steps = new (Button, TextBlock, Func<CancellationToken, Task<ConnectionTestResult>>)[]
            {
                (btnTestSvn, txtSvnTest, ct => ConnectionTester.TestSvnAsync(_settings, ct)),
                (btnTestJenkins, txtJenkinsTest, ct => ConnectionTester.TestJenkinsAsync(_settings, ct)),
                (btnTestFolders, txtFoldersTest, _ => Task.FromResult(TestFoldersNow())),
                (btnTestMySql, txtMySqlTest, ct => ConnectionTester.TestMySqlAsync(_settings, ct)),
                (btnTestDiario, txtDiarioTest, ct => ConnectionTester.TestDiarioAsync(_settings, ct)),
            };
            foreach (var (button, target, test) in steps)
            {
                if (token.IsCancellationRequested) break;
                await RunTestAsync(button, target, test);
            }
        }
        finally { EndTests(); }
        lblInfo.Text = "Testes concluídos: " + txtHealth.Text;
    }

    private ConnectionTestResult TestFoldersNow()
    {
        var root = ConnectionTester.TestFolder("Pasta raiz de geração", _settings.GenerationRoot, required: true);
        var control = ConnectionTester.TestFolder("Pasta de controle", _settings.ControlFolder, required: false);
        var update = ConnectionTester.TestFolder("Pasta de atualização", _settings.UpdateFolder, required: false);
        return new ConnectionTestResult(root.Ok && control.Ok && update.Ok, $"{root.Message} {control.Message} {update.Message}");
    }

    private void BtnOpenScripts_Click(object sender, RoutedEventArgs e) => MnuScripts_Click(sender, e);

    // ------------------------------------------------------------ salvar / descartar

    private async void BtnSaveSettings_Click(object sender, RoutedEventArgs e) =>
        await SafeAsync(SaveSettingsAsync, "Salvar configurações");

    private async Task SaveSettingsAsync()
    {
        btnSaveSettings.IsEnabled = false;
        if (await ValidateAllAsync() is { } bad)
        {
            bad.BringIntoView();
            bad.Focus();
            lblInfo.Text = "Não salvei: corrija os campos marcados.";
            RefreshSettingsState();
            return;
        }
        SaveAll();
        lblInfo.Text = "Configurações salvas.";
    }

    private void BtnDiscardSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_savedForm is not { } f) return;
        if (!MessageDialog.Confirm(this, "Descartar", "Voltar os campos ao último valor salvo?")) return;
        _loadingSettings = true;
        txtSvnUrl.Text = f.SvnUrl;
        txtUser.Text = f.User;
        pwdPassword.Password = f.Password;
        txtPasswordPlain.Text = f.Password;
        chkRemember.IsChecked = f.Remember;
        txtBuildUrl.Text = f.BuildUrl;
        txtJenkinsUrl.Text = f.JenkinsUrl;
        txtRoot.Text = f.Root;
        txtControl.Text = f.Control;
        txtUpdate.Text = f.Update;
        txtScanMinutes.Text = f.ScanMinutes;
        txtSlowMinutes.Text = f.SlowMinutes;
        chkAutoClose.IsChecked = f.AutoClose;
        chkDdlWatch.IsChecked = f.DdlWatch;
        _loadingSettings = false;
        foreach (var fld in _fields) ShowFieldError(fld.Box, fld.Err, null);
        RefreshSettingsState();
        lblInfo.Text = "Campos voltaram ao último valor salvo (as listas são gravadas na hora e não mudam).";
    }

    // ------------------------------------------------------------ destinos de copia: acesso

    private async Task RefreshTargetsReachAsync()
    {
        var gen = ++_reachGen;
        var items = _extraTargets.ToList();
        if (items.Count == 0)
        {
            _unreachableTargets = [];
            txtTargetsReach.Text = "";
            RefreshSettingsState();
            return;
        }
        txtTargetsReach.Text = "Conferindo se as pastas estão acessíveis…";
        txtTargetsReach.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        try
        {
            var results = await Task.WhenAll(items.Select(async i => (Item: i, Ok: await FolderError(i) is null)));
            if (gen != _reachGen) return;
            _unreachableTargets = results.Where(r => !r.Ok).Select(r => r.Item).ToList();
            txtTargetsReach.Text = SettingsView.ReachText(results.Count(r => r.Ok), results.Length, _unreachableTargets);
            txtTargetsReach.SetResourceReference(TextBlock.ForegroundProperty, _unreachableTargets.Count > 0 ? "WarningBrush" : "SuccessBrush");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (gen == _reachGen) txtTargetsReach.Text = "";
        }
        RefreshSettingsState();
    }

    // ------------------------------------------------------------ navegacao, busca e atalhos

    private void GoToSection(SettingsSection s)
    {
        var card = Card(s);
        if (card.Visibility != Visibility.Visible) return;
        var y = card.TransformToAncestor(leftContent).Transform(new Point(0, 0)).Y;
        leftScroll.ScrollToVerticalOffset(Math.Max(0, y - 6));
    }

    private void SettingsNav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string name } || !name.StartsWith("sec") || !Enum.TryParse<SettingsSection>(name[3..], out var s)) return;
        GoToSection(s);
    }

    private void LeftScroll_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        SettingsSection? cur = null;
        foreach (var s in SettingsView.Sections)
        {
            var card = Card(s);
            if (card.Visibility != Visibility.Visible) continue;
            var y = card.TransformToAncestor(leftContent).Transform(new Point(0, 0)).Y;
            if (cur is null || y <= leftScroll.VerticalOffset + 40) cur = s;
        }
        if (leftScroll.ScrollableHeight > 0 && leftScroll.VerticalOffset >= leftScroll.ScrollableHeight - 1)
            cur = SettingsView.Sections.LastOrDefault(s => Card(s).Visibility == Visibility.Visible);
        if (cur == _currentSection) return;
        _currentSection = cur;
        foreach (var s in SettingsView.Sections)
        {
            var title = _navTitle[s];
            title.FontWeight = s == cur ? FontWeights.SemiBold : FontWeights.Normal;
            if (s == cur) title.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryBrush");
            else title.ClearValue(TextBlock.ForegroundProperty);
        }
    }

    private void TxtSettingsSearch_Changed(object sender, TextChangedEventArgs e)
    {
        var q = txtSettingsSearch.Text;
        var any = false;
        foreach (var s in SettingsView.Sections)
        {
            var match = SettingsView.SectionMatches(s, q);
            any |= match;
            Card(s).Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            NavBtn(s).Opacity = match ? 1 : 0.4;
        }
        txtNoMatch.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        _currentSection = null;
        leftScroll.ScrollToTop();
        LeftScroll_ScrollChanged(leftScroll, null!);
    }

    private void ApplyNavLayout()
    {
        var narrow = tabs.ActualWidth > 0 && tabs.ActualWidth < 760;
        colSettingsNav.Width = new GridLength(narrow ? 132 : 190);
        txtSettingsSearch.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        txtShortcutsHint.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Atalhos da aba Configuracoes: Ctrl+S salvar, Ctrl+F buscar, Alt+1..6 ir a secao.</summary>
    private bool HandleSettingsKey(Key key, KeyEventArgs e)
    {
        if (tabs.SelectedIndex != 1) return false;
        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.Control && key == Key.S)
        {
            e.Handled = true;
            if (btnSaveSettings.IsEnabled) BtnSaveSettings_Click(btnSaveSettings, new RoutedEventArgs());
            return true;
        }
        if (mods == ModifierKeys.Control && key == Key.F)
        {
            e.Handled = true;
            txtSettingsSearch.Visibility = Visibility.Visible;
            txtSettingsSearch.Focus();
            txtSettingsSearch.SelectAll();
            return true;
        }
        if (mods == ModifierKeys.Alt && key is >= Key.D1 and <= Key.D6)
        {
            e.Handled = true;
            GoToSection(SettingsView.Sections[key - Key.D1]);
            return true;
        }
        return false;
    }

    private void BtnBrowse_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string name } || FindName(name) is not TextBox box) return;
        var dlg = new OpenFolderDialog { Title = "Escolher pasta" };
        if (box.Text.Trim().Length > 0) dlg.InitialDirectory = box.Text.Trim();
        if (dlg.ShowDialog(this) == true) box.Text = dlg.FolderName;
    }

    private void TglShowPassword_Changed(object sender, RoutedEventArgs e)
    {
        var show = tglShowPassword.IsChecked == true;
        if (show) txtPasswordPlain.Text = pwdPassword.Password;
        else pwdPassword.Password = txtPasswordPlain.Text;
        txtPasswordPlain.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        pwdPassword.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        tglShowPassword.ToolTip = show ? "Ocultar a senha" : "Mostrar a senha";
    }

    private void TxtPasswordPlain_Changed(object sender, TextChangedEventArgs e)
    {
        if (txtPasswordPlain.Visibility == Visibility.Visible) pwdPassword.Password = txtPasswordPlain.Text;
    }
}
