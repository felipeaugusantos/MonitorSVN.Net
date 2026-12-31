using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Reflection;
using System.Windows.Threading;
using MonitorSVN.Models;
using MonitorSVN.Services;

namespace MonitorSVN;

public partial class MainWindow : Window
{
    private readonly SettingsStore _store = new();
    private readonly AppSettings _settings;
    private readonly ObservableCollection<LogEntry> _entries;
    private readonly ObservableCollection<string> _dirs;
    private readonly ObservableCollection<string> _ignored;
    private readonly ObservableCollection<string> _extraTargets;
    private readonly ObservableCollection<string> _ignoredCopies;
    private readonly ICollectionView _view;
    private readonly VersionGrouping _grouping = new();
    private LogSearch _search = new(null);
    private readonly MonitorService _service;
    private readonly ProjectAnalyzer _analyzer;
    private readonly ClosingService _closing;
    private readonly ZipMemory _zips;
    private readonly DispatcherTimer _closingTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    private readonly DispatcherTimer _scheduler = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromMinutes(2) };
    private readonly System.Windows.Forms.NotifyIcon _tray = new();

    private DateTime? _lastRun;
    private bool _running;

    // quem monitora quando ha mais de um operador no servidor (ver MonitorRole)
    private readonly MonitorRole _role;
    private DateTime? _sharedStamp;
    private bool _roleBusy;

    public MainWindow()
    {
        InitializeComponent();
        InitSettingsUx();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 40);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 20);

        stVersion.Text = "v" + AppVersion();
        _settings = _store.Load();
        _notices = new NoticeCenter(Path.Combine(_store.Folder, "avisos.json"));
        _notices.Changed += () => Dispatcher.BeginInvoke(UpdateStatusBar);
        _entries = new ObservableCollection<LogEntry>(_store.LoadEntries());
        _dirs = new ObservableCollection<string>(_settings.Directories);
        _ignored = new ObservableCollection<string>(_settings.IgnoredUsers);
        _extraTargets = new ObservableCollection<string>(_settings.ExtraCopyTargets);
        _ignoredCopies = new ObservableCollection<string>(_settings.IgnoredCopies);
        _service = new MonitorService(_entries);
        _outbox = new AlertOutbox(SendOutboxItemAsync);
        _service.BuildTriggered += OnBuildTriggered;
        _role = new MonitorRole(_settings.ControlFolder);

        // padrao de arquivos de cada versao: na pasta de controle (compartilhado entre operadores) quando houver
        var patternFolder = _role.Enabled && Directory.Exists(_role.Folder) ? _role.Folder : ProjectPatternStore.LocalFolder();
        var patterns = new ProjectPatternStore(patternFolder);
        patterns.SeedFrom(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VarreduraSistema", ProjectPatternStore.FileName));   // aproveita o que o VarreduraSistema ja aprendeu
        _analyzer = new ProjectAnalyzer(patterns);
        _zips = new ZipMemory(patternFolder);
        _closing = new ClosingService(AppLog.Folder, analyzer: _analyzer, zips: _zips);

        ThemeManager.Attach(this);
        ThemeManager.Apply(_settings.Theme switch
        {
            "Dark" => true,
            "Light" => false,
            _ => ThemeManager.SystemPrefersDark()
        });
        UpdateThemeButton();

        lstDirs.ItemsSource = _dirs;
        lstIgnored.ItemsSource = _ignored;
        lstExtraTargets.ItemsSource = _extraTargets;
        lstIgnoredCopies.ItemsSource = _ignoredCopies;
        InitSettingsLists();
        ApplySettingsToControls();
        _auditBase = SettingsAudit.Snapshot(_settings);
        AppLog.Info(SettingsAudit.Summary(_settings));

        // historico de versoes antigas do programa: some com os erros de "versoes" que nao sao versoes (src, padra_atualizado...)
        var cleaned = HistoryCleanup.DismissInvalidVersions(_entries, _settings.Directories);
        foreach (var c in cleaned)
            AppLog.Info($"Registro antigo descartado (versao invalida): r{c.Revision} ('{c.Version}', {c.Author}).");
        if (cleaned.Count > 0) SaveEntriesSafe();

        _view =CollectionViewSource.GetDefaultView(_entries);
        ((ListCollectionView)_view).CustomSort = _grouping;
        _view.Filter = o =>
        {
            if (o is not LogEntry { Dismissed: false } e) return false;
            // pesquisando (revisao, autor ou versao): procura em todos os dias e mostra tambem as linhas recolhidas;
            // com cartao ativo: todos os dias, e a seta de expandir revela tambem os commits que o cartao esconderia
            return ListFilter.ShowRow(e, _chip, _search.IsActive, _search.IsActive && _search.Matches(e),
                _grouping.IsVisible(e), _chip != ListChip.All && !_dayPicked ? null : dtpFilter.SelectedDate);
        };
        dtpFilter.SelectedDate = DateTime.Today;
        _dayPicked = false;
        grid.ItemsSource = _view;
        // contagem e estado vazio acompanham a lista mesmo quando ela muda fora de RefreshGrid (varredura em andamento)
        ((System.Collections.Specialized.INotifyCollectionChanged)grid.Items).CollectionChanged += (_, _) =>
        {
            if (_filterUiPending) return;
            _filterUiPending = true;
            Dispatcher.BeginInvoke(new Action(() => { _filterUiPending = false; UpdateFilterUi(); }), System.Windows.Threading.DispatcherPriority.Background);
        };

        InitTray();

        _scheduler.Tick += async (_, _) => await SafeAsync(OnSchedulerTickAsync, "Agendamento da verificacao");
        _statusTimer.Tick += async (_, _) => await SafeAsync(RefreshStatusAsync, "Atualizacao do status");
        _scheduler.Start();
        _statusTimer.Start();
        _closing.Finished += job => Dispatcher.BeginInvoke(() => OnClosingFinished(job));
        _closingTimer.Tick += (_, _) => RefreshClosingTexts();
        _closingTimer.Start();

        UiKit.SetScale(_settings.UiScale);
        PreviewKeyDown += OnShortcut;
        Loaded += async (_, _) =>
        {
            A11y.Apply(this);
            UiKit.ApplyScale(this);
            if (_store.LoadWarnings.Count > 0) ShowWarning(string.Join(Environment.NewLine, _store.LoadWarnings));
            _ = CheckUpdateAsync();
            _ = RefreshDestinationsAsync();
            _ = RefreshPendingDdlAsync();
            var destTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
            destTimer.Tick += (_, _) => _ = RefreshDestinationsAsync();
            destTimer.Start();
            // primeiro uso (sem repositorio ou diretorios): abre direto nas configuracoes
            if (string.IsNullOrWhiteSpace(_settings.SvnUrl) || _settings.Directories.Count == 0) tabs.SelectedIndex = 1;
            await UpdateRoleAsync();
            AppLog.Info("Papel desta instancia: " + (!_role.Enabled ? "unico (sem pasta de controle)"
                : _role.IsMonitor ? "monitor" : "somente leitura") + ".");
            if (_role.IsMonitor && !string.IsNullOrWhiteSpace(_settings.GenerationRoot))
            {
                // so o monitor grava os eventos da Varredura, entao so ele os limpa (sem corrida entre instancias)
                var root = _settings.GenerationRoot;
                var removed = await Task.Run(() => VarreduraNotifier.Trim(_settings));
                if (removed > 0) AppLog.Info($"Eventos da Varredura: {removed} linha(s) com mais de {VarreduraNotifier.KeepDays} dias removida(s) de {root}.");
            }
            if (_dirs.Count > 0 && _role.IsMonitor) await RunNowAsync("ao abrir o app");
        };
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) HideToTray(); };
        Closing += OnClosing;
    }

    // ---------------------------------------------------------------- configuracao

    private void ApplySettingsToControls()
    {
        _loadingSettings = true;
        txtSvnUrl.Text = _settings.SvnUrl;
        txtJenkinsUrl.Text = _settings.JenkinsUrl;
        txtBuildUrl.Text = _settings.BuildUrlTemplate;
        txtRoot.Text = _settings.GenerationRoot;
        txtControl.Text = _settings.ControlFolder;
        txtUpdate.Text = _settings.UpdateFolder;
        txtSlowMinutes.Text = _settings.SlowAfterMinutes.ToString();
        txtScanMinutes.Text = _settings.ScanIntervalMinutes.ToString();
        chkAutoClose.IsChecked = _settings.AutoClose;
        chkDdlWatch.IsChecked = _settings.DdlWatchEnabled;
        txtUser.Text = _settings.JenkinsUser;
        chkRemember.IsChecked = _settings.RememberCredentials;
        pwdPassword.Password = _settings.RememberCredentials ? _settings.Password : "";
        _loadingSettings = false;
        MarkSettingsSaved();
    }

    private void CollectSettings()
    {
        _settings.SvnUrl = txtSvnUrl.Text.Trim();
        _settings.JenkinsUrl = txtJenkinsUrl.Text.Trim();
        _settings.BuildUrlTemplate = txtBuildUrl.Text.Trim();
        _settings.GenerationRoot = txtRoot.Text.Trim();
        _settings.ControlFolder = txtControl.Text.Trim();
        _settings.UpdateFolder = txtUpdate.Text.Trim();
        _settings.SlowAfterMinutes = AlertCollector.ParseMinutes(txtSlowMinutes.Text, _settings.SlowAfterMinutes);
        txtSlowMinutes.Text = _settings.SlowAfterMinutes.ToString();   // valor invalido volta ao anterior
        _settings.ScanIntervalMinutes = AlertCollector.ParseMinutes(txtScanMinutes.Text, _settings.ScanIntervalMinutes);
        txtScanMinutes.Text = _settings.ScanIntervalMinutes.ToString();
        _settings.AutoClose = chkAutoClose.IsChecked == true;
        _settings.DdlWatchEnabled = chkDdlWatch.IsChecked == true;
        _settings.JenkinsUser = txtUser.Text.Trim();
        _settings.RememberCredentials = chkRemember.IsChecked == true;
        _settings.Password = pwdPassword.Password;
        _settings.Directories = _dirs.ToList();
        _settings.IgnoredUsers = _ignored.ToList();
        _settings.ExtraCopyTargets = _extraTargets.ToList();
        _settings.IgnoredCopies = _ignoredCopies.ToList();
    }

    private SettingsSnapshot _auditBase = new();

    /// <summary>Grava no log o que mudou nas configuracoes desde o ultimo registro (segredos aparecem so como "alterada").</summary>
    private void LogSettingsChanges()
    {
        try
        {
            var now = SettingsAudit.Snapshot(_settings);
            foreach (var line in SettingsAudit.Changes(_auditBase, now)) AppLog.Info("Configuracao alterada: " + line);
            _auditBase = now;
        }
        catch (Exception ex) { AppLog.Warn("Nao foi possivel registrar a alteracao das configuracoes.", ex); }
    }

    private void SaveAll()
    {
        CollectSettings();
        LogSettingsChanges();
        try
        {
            _store.Save(_settings);
            _store.SaveEntries(_entries);
            PublishShared();
            MarkSettingsSaved();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Nao foi possivel salvar as configuracoes.", ex);
            ShowWarning($"Não foi possível salvar: {ex.Message}");
        }
    }

    private void SaveEntriesSafe()
    {
        try { _store.SaveEntries(_entries); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Nao foi possivel salvar o historico.", ex);
        }
        PublishShared();
    }

    // ---------------------------------------------------------------- papel de monitor (varios operadores)

    /// <summary>O monitor publica o historico na pasta de controle; as outras instancias o mostram e quem assumir continua dele.</summary>
    private void PublishShared()
    {
        if (!_role.Enabled || !_role.IsMonitor) return;
        try
        {
            MonitorSharedState.Save(_role.Folder, _entries, _settings.LastScan, _settings.LastRevisions);
            _sharedStamp = MonitorSharedState.LastWriteUtc(_role.Folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Nao foi possivel publicar o historico na pasta de controle.", ex);
        }
    }

    /// <summary>Confirma/assume o papel de monitor e mantem o historico em dia. A rede e acessada fora da thread da tela.</summary>
    private async Task UpdateRoleAsync()
    {
        if (!_role.Enabled || _roleBusy) return;
        _roleBusy = true;
        try
        {
            var was = _role.IsMonitor;
            await Task.Run(() => _role.Evaluate());
            if (_role.IsMonitor && !was)
            {
                AppLog.Info("Esta instancia passou a monitorar o SVN.");
                await LoadSharedAsync(adoptLastScan: true, onlyIfChanged: false);
            }
            else if (!_role.IsMonitor && was)
            {
                AppLog.Warn($"Esta instancia deixou de monitorar. {_role.Status}");
            }
            if (!_role.IsMonitor) await LoadSharedAsync(adoptLastScan: false, onlyIfChanged: true);
            ApplyRoleToWindow();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Falha ao verificar o papel de monitor.", ex);
        }
        finally { _roleBusy = false; }
    }

    private async Task LoadSharedAsync(bool adoptLastScan, bool onlyIfChanged)
    {
        var folder = _role.Folder;
        var stamp = await Task.Run(() => MonitorSharedState.LastWriteUtc(folder));
        if (onlyIfChanged && stamp == _sharedStamp) return;
        var state = await Task.Run(() => MonitorSharedState.TryLoad(folder));
        if (state is null) return;

        _sharedStamp = stamp;
        _entries.Clear();
        foreach (var entry in state.Entries) _entries.Add(entry);
        if (adoptLastScan)
        {
            _settings.LastScan = state.LastScan;
            _settings.LastRevisions = state.LastRevisions ?? new();
        }
        RefreshGrid();
    }

    private void ApplyRoleToWindow()
    {
        var readOnly = _role.Enabled && !_role.IsMonitor;
        Title = readOnly ? "Monitor SVN — somente leitura" : "Monitor SVN";
        btnRun.IsEnabled = !readOnly && !_running;
        if (readOnly) lblInfo.Text = _role.Status;
        UpdateStatusBar();
        RefreshFolderStates(force: true);   // botoes Fechar Local/Cloud acompanham o papel da instancia
    }

    private bool BlockedByRole()
    {
        if (_role.IsMonitor) return false;
        MessageDialog.Info(this, "Monitor SVN", _role.Status.Length > 0 ? _role.Status : "Outra instância está monitorando.");
        return true;
    }

    private void BtnTheme_Click(object sender, RoutedEventArgs e)
    {
        ThemeManager.Apply(!ThemeManager.IsDark);
        _settings.Theme = ThemeManager.IsDark ? "Dark" : "Light";
        UpdateThemeButton();
        SaveAll();
    }

    // lua = "mudar para escuro"; sol = "mudar para claro" (Segoe MDL2 Assets)
    private void UpdateThemeButton() => btnTheme.Content = ThemeManager.IsDark ? "" : "";

    private void BtnModels_Click(object sender, RoutedEventArgs e)
    {
        CollectSettings();
        new ModelosWindow(this, _settings, _entries).ShowDialog();
    }

    private void MnuConsultaSvn_Click(object sender, RoutedEventArgs e)
    {
        CollectSettings();   // usa o que esta na tela agora (URL do SVN e diretorios), mesmo sem ter sido salvo
        OpenSingle(ref _consultaWin, () => new ConsultaSvnWindow(this, _settings, () => _entries.ToList(), SelectRevisionInList, _store.Folder));
    }

    /// <summary>Seleciona na lista principal a revisao pedida pela Consulta SVN. Devolve um aviso se nao deu (filtro, grupo fechado); nulo se selecionou.</summary>
    private string? SelectRevisionInList(string revision)
    {
        var wanted = revision.Trim().TrimStart('r', 'R');
        var candidates = _entries.Where(e => (e.Revision ?? "").Trim().TrimStart('r', 'R') == wanted).ToList();
        if (candidates.Count == 0) return $"A revisão {wanted} não está na lista do monitor.";
        var visible = candidates.FirstOrDefault(e => grid.Items.Contains(e));
        if (visible is null) return $"A revisão {wanted} está na lista, mas escondida pelo filtro ou por um grupo recolhido.";
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        grid.SelectedItem = visible;
        grid.ScrollIntoView(visible);
        return null;
    }

    private void MnuScripts_Click(object sender, RoutedEventArgs e)
    {
        OpenSingle(ref _scriptsWin, () => new ScriptsWindow(this, _settings, () =>
        {
            try { _store.Save(_settings); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("Não salvou a pasta de scripts.", ex); }
        }, new ScriptsRunStore(_store.Folder)));
    }

    private void MnuDdl_Click(object sender, RoutedEventArgs e)
    {
        CollectSettings();
        OpenSingle(ref _ddlWin, () => new DdlWindow(this, _settings, _store.Folder));
    }

    private Window? _scriptsWin, _consultaWin, _ddlWin, _noticesWin;

    /// <summary>Abre a janela sem bloquear a principal; se ja estiver aberta, so a traz para a frente.</summary>
    private static void OpenSingle(ref Window? slot, Func<Window> create)
    {
        if (slot is { IsLoaded: true })
        {
            if (slot.WindowState == WindowState.Minimized) slot.WindowState = WindowState.Normal;
            slot.Activate();
            return;
        }
        var w = create();
        slot = w;
        w.Show();
    }

    private void BtnEmail_Click(object sender, RoutedEventArgs e)
    {
        if (new EmailWindow(this, _settings).ShowDialog() == true) SaveAll();
    }

    private void BtnSummary_Click(object sender, RoutedEventArgs e)
    {
        var jUrl = _settings.JenkinsUrl; var jUser = _settings.JenkinsUser; var jPass = _settings.Password;
        Func<CancellationToken, Task<IReadOnlyList<string>>>? jobLister = string.IsNullOrWhiteSpace(jUrl) ? null : async ct =>
        {
            using var jenkins = new JenkinsClient(jUrl, jUser, jPass);
            return await jenkins.ListJobNamesAsync(ct);
        };
        new ResumoWindow(this, _entries, jobLister, _settings.JenkinsUrl).ShowDialog();
    }

    private void BtnAbout_Click(object sender, RoutedEventArgs e)
    {
        CollectSettings();
        new AboutWindow(this, _store.Folder, _updateAvailable, _updatePath, _settings, _role.IsMonitor ? "Monitorando" : "Só acompanhando",
            recheck: async () => { await CheckUpdateAsync(); return (_updateAvailable, _updatePath); },
            goToSettings: () => tabs.SelectedIndex = 1).ShowDialog();
    }

    /// <summary>
    /// A pasta de controle define o papel de monitor, o padrao de arquivos e a memoria de ZIPs, todos criados ao abrir o
    /// app: a mudanca so vale na proxima abertura. Avisa isso (e se a pasta nao for encontrada).
    /// </summary>
    private async void TxtControl_LostFocus(object sender, RoutedEventArgs e)
    {
        var typed = txtControl.Text.Trim();
        if (string.Equals(typed, _role.Folder, StringComparison.Ordinal)) return;

        SaveAll();
        var text = typed.Length == 0
            ? "O monitoramento compartilhado será desligado. Feche e abra o Monitor SVN para aplicar."
            : "A pasta de controle foi salva. Feche e abra o Monitor SVN para aplicar.";
        if (typed.Length > 0 && (await Reachability.ExistingAsync(new[] { typed }, Reachability.DefaultTimeout)).Count == 0)
            text += $"{Environment.NewLine}{Environment.NewLine}Atenção: não foi possível acessar essa pasta agora ({typed}). " +
                    "Sem acesso a ela, o programa abre em somente leitura.";
        MessageDialog.Info(this, "Pasta de controle", text);
    }

    // ---------------------------------------------------------------- coluna Destino

    private readonly Dictionary<(string Name, bool Cloud), (DateTime At, IReadOnlyList<string> Found)> _destCache = new();
    private bool _destBusy;
    private (DateTime At, IReadOnlyList<string> Jobs)? _jobsCache;
    private static readonly TimeSpan DestTtlFound = TimeSpan.FromMinutes(30), DestTtlMissing = TimeSpan.FromMinutes(3);

    /// <summary>
    /// Para cada versao pronta para copiar, procura (sem copiar) a pasta de destino e mostra na coluna Destino. A busca na rede roda em
    /// segundo plano, com cache, e uma por vez; rede fora do ar vira "destino inacessivel" sem travar a tela.
    /// </summary>
    private async Task RefreshDestinationsAsync()
    {
        if (_destBusy) return;
        _destBusy = true;
        try
        {
            var roots = CopyRules.DefaultTargetRoots.Concat(_settings.ExtraCopyTargets)
                .Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var today = DateTime.Today;
            var jobs = new List<(LogEntry Entry, bool Cloud)>();
            foreach (var e in _entries.Where(e => !e.Dismissed && e.Timestamp.Date >= today.AddDays(-7)))
                foreach (var cloud in new[] { false, true })
                {
                    if (DestinationCheck.IsReady(e, cloud)) jobs.Add((e, cloud));
                    else SetDest(e, cloud, DestinationInfo.None);
                }
            if (jobs.Count == 0) return;

            var jobNames = await GetJobNamesAsync();
            var reachable = await WithTimeout(Task.Run(() => roots.Where(Directory.Exists).ToList()), TimeSpan.FromSeconds(20));
            foreach (var (entry, cloud) in jobs.Take(40))
            {
                if (reachable is null || reachable.Count == 0) { SetDest(entry, cloud, DestinationCheck.Unreachable(cloud, roots)); continue; }
                var name = Path.GetFileName(FolderFor(entry, cloud));
                var key = (name, cloud);
                IReadOnlyList<string>? found = null;
                if (_destCache.TryGetValue(key, out var hit) &&
                    DateTime.Now - hit.At < (hit.Found.Count > 0 ? DestTtlFound : DestTtlMissing)) found = hit.Found;
                else
                {
                    var names = CopyRules.DestinationNames(name, cloud);
                    found = await WithTimeout(Task.Run(() => DestinationFinder.Find(reachable, names, null, CancellationToken.None)), TimeSpan.FromSeconds(60));
                    if (found is null) { SetDest(entry, cloud, DestinationCheck.Unreachable(cloud, roots)); continue; }   // nao guarda no cache
                    _destCache[key] = (DateTime.Now, found);
                }
                var (verdict, latest) = jobNames is null ? (ReleaseVerdict.Unknown, null) : ReleaseRules.Evaluate(name, jobNames);
                SetDest(entry, cloud, DestinationCheck.Describe(name, cloud, roots, found, verdict, latest));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Warn("Nao foi possivel conferir os destinos de copia.", ex);
        }
        finally { _destBusy = false; }
    }

    /// <summary>Nomes dos jobs do Jenkins (cache de 10 min); null se nao der para consultar, e a regra da ultima release fica de fora.</summary>
    private async Task<IReadOnlyList<string>?> GetJobNamesAsync()
    {
        if (_jobsCache is { } c && DateTime.Now - c.At < TimeSpan.FromMinutes(10)) return c.Jobs;
        if (string.IsNullOrWhiteSpace(_settings.JenkinsUrl)) return null;
        var url = _settings.JenkinsUrl; var user = _settings.JenkinsUser; var pass = _settings.Password;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var jobs = await Task.Run(async () =>
            {
                using var jenkins = new JenkinsClient(url, user, pass);
                return await jenkins.ListJobNamesAsync(cts.Token);
            });
            _jobsCache = (DateTime.Now, jobs);
            return jobs;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or UriFormatException
                                      or System.Text.Json.JsonException or ArgumentException)
        {
            AppLog.Warn("Coluna Destino: nao foi possivel consultar a ultima release no Jenkins.", ex);
            return _jobsCache?.Jobs;
        }
    }

    private static async Task<T?> WithTimeout<T>(Task<T> task, TimeSpan timeout) where T : class
    {
        var done = await Task.WhenAny(task, Task.Delay(timeout));
        return done == task ? await task : null;
    }

    private static void SetDest(LogEntry e, bool cloud, DestinationInfo info)
    {
        if (cloud) e.CloudDest = info; else e.LocalDest = info;
    }

    private CancellationTokenSource? _scanCts;

    /// <summary>Atalhos de teclado (lista em <see cref="Shortcuts"/>). Combinacoes com Ctrl nao atrapalham a digitacao nos campos.</summary>
    private void OnShortcut(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
        if (HandleSettingsKey(key, e)) return;
        if (Shortcuts.Resolve(key, System.Windows.Input.Keyboard.Modifiers) is not { } action) return;
        e.Handled = true;
        switch (action)
        {
            case ShortcutAction.ForceScan: if (btnRun.IsEnabled) BtnRun_Click(btnRun, new RoutedEventArgs()); break;
            case ShortcutAction.Search: tabs.SelectedIndex = 0; txtSearch.Focus(); txtSearch.SelectAll(); break;
            case ShortcutAction.TabMonitor: tabs.SelectedIndex = 0; break;
            case ShortcutAction.TabSettings: tabs.SelectedIndex = 1; break;
            case ShortcutAction.ClearFilters: tabs.SelectedIndex = 0; ClearListFilters(); break;
            case ShortcutAction.ErrorsOnly: tabs.SelectedIndex = 0; StErrors_Click(this, null!); break;
            case ShortcutAction.OpenConsultaSvn: MnuConsultaSvn_Click(this, new RoutedEventArgs()); break;
            case ShortcutAction.OpenScripts: MnuScripts_Click(this, new RoutedEventArgs()); break;
            case ShortcutAction.OpenDdl: MnuDdl_Click(this, new RoutedEventArgs()); break;
            case ShortcutAction.OpenNotices: MnuAvisos_Click(this, new RoutedEventArgs()); break;
            case ShortcutAction.About: BtnAbout_Click(this, new RoutedEventArgs()); break;
            case ShortcutAction.ZoomIn: ChangeScale(UiKit.Scale + UiKit.ScaleStep); break;
            case ShortcutAction.ZoomOut: ChangeScale(UiKit.Scale - UiKit.ScaleStep); break;
            case ShortcutAction.ZoomReset: ChangeScale(1.0); break;
        }
    }

    private void ChangeScale(double value)
    {
        UiKit.SetScale(value);
        _settings.UiScale = UiKit.Scale;
        lblInfo.Text = $"Tamanho da interface: {UiKit.Scale:P0}. Ctrl+0 restaura.";
        try { _store.Save(_settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Warn("Nao salvou o tamanho da interface.", ex); }
    }

    private void BtnCancelScan_Click(object sender, RoutedEventArgs e)
    {
        if (_scanCts is not { IsCancellationRequested: false }) return;
        _scanCts.Cancel();
        btnCancelScan.IsEnabled = false;
        lblInfo.Text = "Cancelando… termina o passo em andamento.";
    }

    private void CopyDiagnostic(string body, string what)
    {
        try
        {
            Clipboard.SetText(UiText.Diagnostic(body, AppVersion(), Environment.MachineName, DateTime.Now));
            lblInfo.Text = $"{what} copiado para a área de transferência.";
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            lblInfo.Text = "Não foi possível acessar a área de transferência. Tente de novo.";
        }
    }

    private void BtnCopyWarn_Click(object sender, RoutedEventArgs e) => CopyDiagnostic(lblWarn.Text, "Aviso");

    private void BtnCopyDetail_Click(object sender, RoutedEventArgs e) => CopyDiagnostic(lblDetail.Text, _detailLabel);

    private void BtnDismissWarn_Click(object sender, RoutedEventArgs e) => warnBanner.Visibility = Visibility.Collapsed;

    private void BtnAddDir_Click(object sender, RoutedEventArgs e)
    {
        var text = InputDialog.Prompt(this, "Incluir diretório/versão", "Path (para vários, separe com ;):");
        if (text is null) return;
        var added = 0;
        foreach (var item in SettingsView.SplitItems(text))
        {
            var dir = SvnLogParser.NormalizeDir(item, txtSvnUrl.Text);
            if (SettingsView.IsDuplicate(_dirs, dir)) continue;
            _dirs.Add(dir);
            added++;
        }
        if (added == 0) MessageDialog.Info(this, "Monitor SVN", "Esse diretório já está na lista.");
        SaveAll();
    }

    private void BtnDelDir_Click(object sender, RoutedEventArgs e) => RemoveSelected(lstDirs, _dirs, "Remover esse item do monitoramento?");

    private void BtnAddUser_Click(object sender, RoutedEventArgs e)
    {
        var text = InputDialog.Prompt(this, "Ignorar usuário", "Usuário (para vários, separe com ;):");
        if (text is null) return;
        var added = 0;
        foreach (var item in SettingsView.SplitItems(text))
        {
            if (SettingsView.IsDuplicate(_ignored, item)) continue;
            _ignored.Add(item);
            added++;
        }
        if (added == 0) MessageDialog.Info(this, "Monitor SVN", "Esse usuário já está na lista.");
        SaveAll();
    }

    private async void BtnAddTarget_Click(object sender, RoutedEventArgs e)
    {
        var text = InputDialog.Prompt(this, "Incluir destino de cópia", "Pasta de rede (para várias, separe com ;):");
        if (text is null) return;

        var valid = new List<string>();
        var problems = new List<string>();
        foreach (var item in SettingsView.SplitItems(text))
        {
            var (value, error) = CopyRules.NormalizeExtraTarget(item, _extraTargets.Concat(valid).Concat(CopyRules.DefaultTargetRoots));
            if (value is null) problems.Add(error!); else valid.Add(value);
        }
        if (problems.Count > 0) MessageDialog.Info(this, "Destino de cópia", string.Join(Environment.NewLine, problems.Distinct()));
        if (valid.Count == 0) return;

        // rede fora do ar nao deve impedir de cadastrar: so confirma
        var reachable = await Reachability.ExistingAsync(valid, Reachability.DefaultTimeout);
        var unreachable = valid.Except(reachable).ToList();
        if (unreachable.Count > 0 && !MessageDialog.Confirm(this, "Atenção",
                $"Não foi possível acessar agora:{Environment.NewLine}{string.Join(Environment.NewLine, unreachable)}{Environment.NewLine}{Environment.NewLine}Incluir mesmo assim?"))
            valid = valid.Except(unreachable).ToList();

        // enquanto esperava a rede, a mesma pasta pode ter sido incluida por outro clique
        valid = valid.Where(v => !_extraTargets.Contains(v, StringComparer.OrdinalIgnoreCase)).ToList();
        foreach (var v in valid) _extraTargets.Add(v);
        if (valid.Count > 0) SaveAll();
    }

    private void BtnAddIgnoredCopy_Click(object sender, RoutedEventArgs e)
    {
        var text = InputDialog.Prompt(this, "Ignorar cópia", "Trecho do nome da versão = rótulo (ex.: 74.150.100 = Mazza  ou  40.05 = Cópia específica). Para várias, separe com ;");
        if (text is null) return;
        var added = 0;
        var bad = new List<string>();
        foreach (var item in SettingsView.SplitItems(text))
        {
            if (CopyIgnore.Parse(item) is not { } rule) { bad.Add(item); continue; }
            var formatted = CopyIgnore.Format(rule);
            if (SettingsView.IsDuplicate(_ignoredCopies, formatted)) continue;
            _ignoredCopies.Add(formatted);
            added++;
        }
        if (bad.Count > 0)
            MessageDialog.Info(this, "Ignorar cópia", "Use só números separados por ponto, como 74.150.100 ou 40.05, e se quiser um rótulo depois do =. Não aceito: " + string.Join("; ", bad));
        if (added > 0) SaveAll();
    }

    private void BtnDelIgnoredCopy_Click(object sender, RoutedEventArgs e) =>
        RemoveSelected(lstIgnoredCopies, _ignoredCopies, "Remover essa regra de cópia ignorada?");

    private void BtnDelTarget_Click(object sender, RoutedEventArgs e) =>
        RemoveSelected(lstExtraTargets, _extraTargets, "Remover esse destino de cópia?");

    private void BtnDelUser_Click(object sender, RoutedEventArgs e) => RemoveSelected(lstIgnored, _ignored, "Remover esse item da lista de usuários ignorados?");

    private void RemoveSelected(System.Windows.Controls.ListBox list, ObservableCollection<string> items, string question)
    {
        if (list.SelectedItem is not string selected)
        {
            MessageDialog.Info(this, "Monitor SVN", "Selecione um item!");
            return;
        }

        if (!MessageDialog.Confirm(this, "Atenção", question)) return;

        items.Remove(selected);
        SaveAll();
    }

    // ---------------------------------------------------------------- monitoramento

    private async void BtnRun_Click(object sender, RoutedEventArgs e)
    {
        if (BlockedByRole()) return;
        await SafeAsync(() => RunNowAsync("pedida pelo operador"), "Verificacao");
    }

    private async Task OnSchedulerTickAsync()
    {
        ExpireNew();
        await UpdateRoleAsync();
        UpdateScanState();
        if (!_role.IsMonitor) return;
        CheckWatchdog();
        if (_running || _dirs.Count == 0) return;

        // a cada N minutos alinhados ao relogio (60 = hora cheia, como no app Delphi)
        if (ScanSchedule.IsDue(DateTime.Now, _lastRun, _settings.ScanIntervalMinutes))
            await RunNowAsync($"agendada (a cada {_settings.ScanIntervalMinutes} min)");
    }

    private readonly DateTime _startedAt = DateTime.Now;
    private DateTime? _staleAlertedFor;

    /// <summary>Avisa (uma vez por periodo parado) se o proprio monitor ficou tempo demais sem uma varredura completa.</summary>
    private void CheckWatchdog()
    {
        var now = DateTime.Now;
        if (!ScanWatchdog.IsStale(now, _settings.LastScan, _startedAt, _settings.ScanIntervalMinutes)) return;
        var reference = ScanWatchdog.Reference(_settings.LastScan, _startedAt);
        if (_staleAlertedFor == reference) return;   // ja avisou deste periodo; uma varredura completa rearma
        _staleAlertedFor = reference;

        var text = ScanWatchdog.Message(now, reference);
        AppLog.Warn(text);
        Record(NoticeKind.Monitor, NoticeSeverity.Error, "Sem varredura completa", text);
        ShowWarning(text);
        _outbox.EnqueueNotice("Monitor SVN: sem varredura completa", text, _settings, now);
        _ = FlushOutboxAsync();
    }

    /// <summary>
    /// Metodos async void e lambdas de timer nao tem quem capture a excecao: ela chegaria ao Windows e fecharia o
    /// programa. Aqui ela vira registro no log e faixa de alerta.
    /// </summary>
    private async Task SafeAsync(Func<Task> action, string what)
    {
        try { await action(); }
        catch (Exception ex)
        {
            AppLog.Error($"{what} falhou.", ex);
            try { ShowWarning($"{what} falhou: {ex.Message}"); } catch (Exception) { /* janela ja fechando */ }
        }
    }

    private async Task RunNowAsync(string origin)
    {
        if (_running || !_role.IsMonitor) return;
        _running = true;
        UpdateScanState();
        btnRun.IsEnabled = false;
        progress.Visibility = Visibility.Visible;
        _scanCts = new CancellationTokenSource();
        btnCancelScan.IsEnabled = true;
        btnCancelScan.Visibility = Visibility.Visible;
        var scanToken = _scanCts.Token;
        warnBanner.Visibility = Visibility.Collapsed;
        SaveAll();

        var started = DateTime.Now;
        var cancelled = false;
        AppLog.Info($"Varredura iniciada: {origin} ({_dirs.Count} diretorios).");
        try
        {
            var messages = await _service.RunAsync(_settings, new Progress<string>(m => lblInfo.Text = m), scanToken);
            if (JenkinsClient.SendsCredentialsInsecurely(_settings.JenkinsUrl, _settings.JenkinsUser) ||
                JenkinsClient.SendsCredentialsInsecurely(_settings.BuildUrlTemplate, _settings.JenkinsUser))
                messages.Insert(0, "Atenção: a URL do Jenkins usa HTTP (sem criptografia) em outra máquina. " +
                                   "Usuário e senha trafegam em texto legível na rede. Use HTTPS.");
            await RunDdlWatchAsync(messages, scanToken);
            foreach (var m in messages)
            {
                AppLog.Warn(m);
                if (!m.StartsWith("DDL:", StringComparison.Ordinal)) Record(NoticeKind.Monitor, NoticeSeverity.Warning, "Aviso da varredura", m);
            }
            AppLog.Info($"Varredura concluida em {(DateTime.Now - started).TotalSeconds:0.0}s com {messages.Count} aviso(s).");
            if (messages.Count > 0) ShowWarning(string.Join(Environment.NewLine, messages));
        }
        catch (OperationCanceledException) when (scanToken.IsCancellationRequested)
        {
            cancelled = true;
            AppLog.Info("Varredura cancelada pelo operador.");
        }
        catch (Exception ex)
        {
            AppLog.Error("Varredura falhou.", ex);
            ShowWarning(ex.Message);
        }
        finally
        {
            btnCancelScan.Visibility = Visibility.Collapsed;
            _ = CheckUpdateAsync();
            _ = RefreshDestinationsAsync();
            _scanCts?.Dispose();
            _scanCts = null;
            if (cancelled)
                lblInfo.Text = $"Varredura cancelada às {DateTime.Now:HH:mm}. Clique em Forçar monitoramento para repetir.";   // _lastRun nao avanca: a proxima rodada repete
            else
            {
            _lastRun = DateTime.Now;
            var next = ScanSchedule.Next(_lastRun.Value, _settings.ScanIntervalMinutes);
            lblInfo.Text = $"Última verificação: {_lastRun:HH:mm} / Próxima verificação: {next:HH:mm}";
            }
            progress.Visibility = Visibility.Collapsed;
            btnRun.IsEnabled = true;
            _running = false;
            RefreshGrid();
            SaveAll();
        }
    }

    /// <summary>Confere os scripts DDL dos reqs commitados (so leitura). Falha aqui vira aviso e nunca derruba a varredura.</summary>
    private async Task RunDdlWatchAsync(List<string> messages, CancellationToken ct)
    {
        if (!DdlWatch.IsReady(_settings)) { SetDdlStatus("DDL: desligado", "TextMutedBrush"); return; }
        try
        {
            lblInfo.Text = "Conferindo os scripts DDL dos requisitos...";
            var outcome = await DdlWatch.RunAsync(_settings, _store.Folder, ct);
            foreach (var p in outcome.Problems) messages.Add("DDL: " + p);
            await RefreshPendingDdlAsync();
            var at = DateTime.Now.ToString("HH:mm");
            if (outcome.Problems.Count > 0) SetDdlStatus($"DDL: {outcome.Problems.Count} problema(s) às {at}", "DangerBrush");
            else if (outcome.Subject is not null) SetDdlStatus($"DDL: a aplicar (aviso às {at})", "WarningBrush");
            else SetDdlStatus($"DDL: em dia ({at})", "SuccessBrush");
            if (outcome.Subject is null) return;

            AppLog.Warn($"DDL: {outcome.Subject}. Relatorio: {outcome.ReportPath}");
            Record(NoticeKind.Ddl, NoticeSeverity.Warning, outcome.Subject, outcome.Text);
            try
            {
                _tray.Visible = true;
                _tray.ShowBalloonTip(15000, "Scripts DDL a aplicar", outcome.Subject, System.Windows.Forms.ToolTipIcon.Warning);
            }
            catch (Exception ex) { AppLog.Warn("Nao foi possivel mostrar o aviso de DDL na bandeja.", ex); }
            _outbox.EnqueueNotice("Monitor SVN: " + outcome.Subject, outcome.Text, _settings, DateTime.Now, AlertOutbox.DdlThread);
            _ = FlushOutboxAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Warn("Conferencia dos scripts DDL falhou.", ex);
            SetDdlStatus("DDL: falhou", "DangerBrush");
            messages.Add("DDL: " + ex.Message);
        }
    }

    private bool _resolvingSuspects;

    private async Task RefreshStatusAsync()
    {
        // quem nao monitora nao consome concluido.txt/erro.txt nem avisa: o monitor faz isso (evita aviso em dobro)
        if (!_role.IsMonitor) return;
        var finished = _service.RefreshStatus(_settings);
        VarreduraNotifier.Flush(_settings);   // eventos que nao puderam ser gravados antes (pasta de rede fora do ar)
        // o Jenkins e a segunda fonte: pega build abortado/falho sem arquivo e job parado na fila
        try { finished |= await _service.RefreshJenkinsAsync(_settings, CancellationToken.None); }
        catch (Exception ex) { AppLog.Warn("Consulta ao Jenkins falhou.", ex); }
        if (finished) AutoCloseGenerated();
        RefreshGrid();
        SaveEntriesSafe();

        // um build terminou (os da mesma versao que esperavam ja podem sair) ou ja passou a espera depois de uma falha
        // de disparo (Jenkins que voltou): dispara os pendentes sem esperar a proxima varredura
        if (!_running && (finished || _service.CanRetryPending(DateTime.Now))) await TriggerWaitingAsync();

        // o provavel responsavel entra no aviso: espera a pesquisa no SVN, mas no maximo 15 s
        var resolving = ResolveSuspectsOnceAsync();
        await Task.WhenAny(resolving, Task.Delay(TimeSpan.FromSeconds(15)));
        NotifyAlerts();
        _ = FlushOutboxAsync();   // reenvia o que falhou antes
        SaveEntriesSafe();
        await resolving;
    }

    private async Task ResolveSuspectsOnceAsync()
    {
        if (_resolvingSuspects) return;
        _resolvingSuspects = true;
        try
        {
            await _service.ResolveSuspectsAsync(_settings, CancellationToken.None);
            SaveEntriesSafe();
        }
        catch (Exception ex) { AppLog.Warn("Pesquisa do responsavel pelo erro falhou.", ex); }
        finally { _resolvingSuspects = false; }
    }

    /// <summary>Avisa (balão da bandeja + faixa na janela) sobre erros novos e builds demorando. Cada linha avisa uma vez.</summary>
    private void NotifyAlerts()
    {
        var alerts = AlertCollector.Collect(_entries, DateTime.Now, TimeSpan.FromMinutes(_settings.SlowAfterMinutes), _settings.NotifySuccess);
        if (alerts.Count == 0) return;

        foreach (var a in alerts)
        {
            AppLog.Warn("Aviso: " + a.Message);
            Record(NoticeKind.Build, a.Kind switch { AlertKind.Error => NoticeSeverity.Error, AlertKind.Slow => NoticeSeverity.Warning, _ => NoticeSeverity.Info },
                a.Kind switch { AlertKind.Error => "Versão com erro", AlertKind.Slow => "Build demorando", _ => "Versão gerada" }, a.Message);
        }
        var title = AlertCollector.Title(alerts);
        var text = AlertCollector.Describe(alerts);

        try
        {
            _tray.Visible = true;   // o balão precisa do ícone; ele some de novo se a janela estiver aberta
            var onlyGood = alerts.All(a => a.Kind == AlertKind.Success);
            _tray.ShowBalloonTip(15000, title, text,
                onlyGood ? System.Windows.Forms.ToolTipIcon.Info : System.Windows.Forms.ToolTipIcon.Warning);
        }
        catch (Exception ex) { AppLog.Warn("Nao foi possivel mostrar o aviso na bandeja.", ex); }

        if (IsVisible && alerts.Any(a => a.Kind != AlertKind.Success)) ShowWarning(title + Environment.NewLine + text);   // boa noticia nao vira faixa de alerta

        _outbox.EnqueueAlerts(alerts, _settings, DateTime.Now);
        _ = FlushOutboxAsync();
    }

    private readonly AlertOutbox _outbox;
    private NoticeCenter _notices = new();

    private void Record(NoticeKind kind, NoticeSeverity sev, string title, string text) =>
        _notices.Add(kind, sev, title, text, DateTime.Now);

    private Task SendOutboxItemAsync(OutboxItem item, CancellationToken ct) => item.Channel switch
    {
        OutboxChannel.Email => EmailNotifier.SendAsync(_settings, item.Subject, item.Text, ct),
        _ => ChatNotifier.SendAsync(_settings, item.Text, ct, threadKey: item.ThreadKey)
    };

    /// <summary>Envia o que esta na fila (inclusive as tentativas que ja venceram). So o que foi desistido vira faixa de alerta.</summary>
    private async Task FlushOutboxAsync()
    {
        try
        {
            foreach (var problem in await _outbox.FlushAsync(DateTime.Now))
                ShowWarning(problem);
        }
        catch (Exception ex) { AppLog.Warn("Fila de avisos falhou.", ex); }
    }

    private async Task TriggerWaitingAsync()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        if (!_entries.Any(e => e.Status == BuildStatus.Pending && !e.Dismissed && MonitorService.IsRecent(e, today))) return;

        _running = true;
        btnRun.IsEnabled = false;
        try
        {
            var messages = await _service.TriggerPendingAsync(_settings, null, CancellationToken.None);
            foreach (var m in messages) AppLog.Warn(m);
            if (messages.Count > 0) ShowWarning(string.Join(Environment.NewLine, messages));
        }
        catch (Exception ex)
        {
            AppLog.Error("Disparo dos pendentes falhou.", ex);
            ShowWarning(ex.Message);
        }
        finally
        {
            btnRun.IsEnabled = true;
            _running = false;
            RefreshGrid();
            SaveEntriesSafe();
        }
    }

    // ---------------------------------------------------------------- fechamento da versao (BAT)

    /// <summary>
    /// Pasta de uma versao gerada: a mesma que o Jenkins escreve e onde roda o fechamento. Cada versao tem a Local
    /// (nome da versao) e a Cloud (nome da versao + _CLOUD).
    /// </summary>
    private string FolderFor(LogEntry entry, bool cloud) => VersionFolders.PathFor(_settings.GenerationRoot, entry.Version, cloud);

    private static string KindName(bool cloud) => cloud ? "Cloud" : "Local";

    // fechamento automatico: so a instancia que monitora; a copia sempre pede confirmacao
    private readonly HashSet<string> _chained = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _copyPrompts = new();
    private bool _prompting;

    private void AutoCloseGenerated()
    {
        if (!_settings.AutoClose || !_role.IsMonitor) return;
        foreach (var entry in AutoChain.SelectForClosing(_entries, DateTime.Now))
        {
            entry.AutoClosed = true;   // uma tentativa so por linha
            // as duas pastas da versao (Local e Cloud) fecham juntas; so as que existem e ainda tem o que compactar
            foreach (var cloud in new[] { false, true })
            {
                var folder = FolderFor(entry, cloud);
                if (!Directory.Exists(folder)) continue;
                if (ClosingService.PendingFiles(folder).Count == 0)
                {
                    AppLog.Info($"Fechamento automatico ignorado ({entry.Version}, {KindName(cloud)}): nada a compactar em {folder}.");
                    continue;
                }
                var reason = _closing.Enqueue(folder);
                if (reason is not null)
                {
                    AppLog.Warn($"Fechamento automatico de {entry.Version} ({KindName(cloud)}) nao iniciado: {reason}");
                    ShowWarning($"Fechamento automático de {entry.Version} ({KindName(cloud)}) não iniciado: {reason}");
                    continue;
                }
                _chained.Add(folder);
                AppLog.Info($"Fechamento automatico iniciado: {entry.Version} ({KindName(cloud)}).");
            }
        }
        SaveEntriesSafe();
    }

    /// <summary>Depois do fechamento automatico, pergunta se copia agora. Espera a janela estar visivel.</summary>
    private void ProcessCopyPrompts()
    {
        if (_prompting || !IsVisible || WindowState == WindowState.Minimized) return;
        _prompting = true;
        try
        {
            while (_copyPrompts.Count > 0)
            {
                var folder = _copyPrompts.Dequeue();
                var name = Path.GetFileName(folder);
                var title = CopyRules.TitleFor(ClosingService.IsCloud(name));
                var answer = MessageDialog.Confirm(this, "Fechamento concluído",
                    $"O fechamento de {name} terminou.{Environment.NewLine}{Environment.NewLine}" +
                    $"Iniciar a cópia agora ({title})? Ela remove da origem os ZIPs copiados.");
                if (!answer) { AppLog.Info($"Copia de {name} adiada pelo operador."); continue; }
                TryOpenCopy(folder);
            }
        }
        finally { _prompting = false; }
    }

    /// <summary>Situacao do fechamento de uma pasta e, se ela gerou menos ZIPs que o normal, o aviso.</summary>
    private (string Text, string Hint) ClosingPart(string folder, bool cloud)
    {
        var text = _closing.ProgressText(folder);
        var hint = "";
        // menos ZIPs que o maior total ja gerado nesta pasta: alerta (some enquanto um fechamento esta rodando)
        if (!_closing.IsActive(folder) && _zips.GetRecord(Path.GetFileName(folder)) is { BelowMax: true } record)
        {
            var zips = $"{record.LastZips}/{record.MaxZips} ZIPs";
            text = text.Length > 0 ? $"{text} ({zips})" : zips;
            hint = $"Atenção ({KindName(cloud)}): o último fechamento gerou {record.LastZips} ZIP(s), mas esta pasta já gerou {record.MaxZips}. Confira se falta algum arquivo.";
        }
        return (text, hint);
    }

    private int _folderTick;

    /// <summary>
    /// Pastas Local e Cloud de cada versao: verde so depois de passar pelo fechamento (nada de .exe/.dll/.bpl solto e
    /// com ZIPs); vermelho se ainda nao foi fechada ou nao existe. Le o disco, entao roda a cada poucos segundos.
    /// </summary>
    private void RefreshFolderStates(bool force = false)
    {
        if (!force && _folderTick++ % 5 != 0) return;
        // versao com build em andamento: o Jenkins esta escrevendo na pasta, nao pode limpar
        var building = _entries.Where(e => e.Status == BuildStatus.InProgress)
            .Select(e => VersionFolders.BaseName(e.Version)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _entries)
        {
            var local = FolderFor(entry, false);
            var cloud = FolderFor(entry, true);
            var localActive = _closing.IsActive(local);
            var cloudActive = _closing.IsActive(cloud);
            entry.LocalState = VersionFolders.StateOf(local, localActive);
            entry.CloudState = VersionFolders.StateOf(cloud, cloudActive);
            var generated = entry.Status == BuildStatus.Generated;
            var busy = building.Contains(VersionFolders.BaseName(entry.Version));
            entry.CanCleanLocal = !busy && !localActive && entry.LocalState != FolderState.Missing && FolderCleaner.HasRemovable(local);
            entry.CanCleanCloud = !busy && !cloudActive && entry.CloudState != FolderState.Missing && FolderCleaner.HasRemovable(cloud);
            entry.CanCloseLocal = VersionFolders.CanClose(generated, entry.LocalState, localActive, _role.IsMonitor);
            entry.CanCloseCloud = VersionFolders.CanClose(generated, entry.CloudState, cloudActive, _role.IsMonitor);
        }
        UpdateChips();   // "Prontos para copiar" depende do estado das pastas
    }

    /// <summary>
    /// Build novo da versao: o resultado do fechamento anterior (Local e Cloud) sai da coluna, para a coluna
    /// ficar limpa ate o proximo fechamento. Um fechamento em andamento nao e mexido.
    /// </summary>
    private void OnBuildTriggered(LogEntry entry)
    {
        var cleared = _closing.Forget(FolderFor(entry, cloud: false)) | _closing.Forget(FolderFor(entry, cloud: true));
        if (!cleared) return;
        AppLog.Info($"Fechamento anterior de {entry.Version} limpo: novo build disparado (r{entry.Revision}).");
        Dispatcher.BeginInvoke(RefreshClosingTexts);
    }

    private void RefreshClosingTexts()
    {
        RefreshFolderStates();
        foreach (var entry in _entries)
        {
            var local = ClosingPart(FolderFor(entry, false), cloud: false);
            var cloud = ClosingPart(FolderFor(entry, true), cloud: true);
            var text = VersionFolders.ComposeColumn(local.Text, cloud.Text);
            var hint = string.Join(Environment.NewLine + Environment.NewLine, new[] { local.Hint, cloud.Hint }.Where(h => h.Length > 0));
            if (entry.ClosingText != text) entry.ClosingText = text;
            if (entry.ZipHint != hint) entry.ZipHint = hint;
        }
    }

    /// <summary>Liga/desliga os itens do menu conforme as pastas Local e Cloud existam para a linha clicada.</summary>
    private void UpdateVersionMenu(LogEntry entry)
    {
        foreach (var (item, cloud) in new[] { (mnuCloseLocal, false), (mnuCloseCloud, true), (mnuCopyLocal, false), (mnuCopyCloud, true), (mnuCleanLocal, false), (mnuCleanCloud, true) })
        {
            var folder = FolderFor(entry, cloud);
            var exists = Directory.Exists(folder);
            var valid = exists;
            string reason = exists ? folder : $"Pasta não encontrada: {folder}";
            if (exists && (item == mnuCloseLocal || item == mnuCloseCloud) && !(cloud ? entry.CanCloseCloud : entry.CanCloseLocal))
            { valid = false; reason = "Já está fechada ou a versão ainda não foi gerada"; }
            else if (exists && (item == mnuCleanLocal || item == mnuCleanCloud) && !(cloud ? entry.CanCleanCloud : entry.CanCleanLocal))
            { valid = false; reason = "Nada para limpar, ou a pasta está em uso agora"; }
            item.IsEnabled = valid;
            item.ToolTip = reason;
        }
        // itens que nao dependem da pasta voltam a valer (podem ter sido desligados pela selecao multipla)
        if (grid.ContextMenu is { } menu)
        {
            var folderItems = new[] { mnuCloseLocal, mnuCloseCloud, mnuCopyLocal, mnuCopyCloud, mnuCleanLocal, mnuCleanCloud };
            foreach (var mi in menu.Items.OfType<System.Windows.Controls.MenuItem>().Where(m => !folderItems.Contains(m) && m != mnuCopyRevs && m != mnuOpenJenkinsAll))
            { mi.IsEnabled = true; mi.ClearValue(FrameworkElement.ToolTipProperty); }
        }
        ApplyMultiSelectionToMenu();
    }

    /// <summary>Clique em "Local" ou "Cloud" na coluna Pastas: abre a pasta no Explorer.</summary>
    private void OpenFolder_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LogEntry entry, Tag: string kind }) return;
        e.Handled = true;
        CollectSettings();
        var folder = FolderFor(entry, cloud: kind == "Cloud");
        if (!Directory.Exists(folder))
        {
            MessageDialog.Info(this, "Pasta não encontrada", $"A pasta {kind} desta versão não existe:{Environment.NewLine}{folder}");
            return;
        }
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true }); }
        catch (Exception ex)
        {
            AppLog.Warn($"Nao foi possivel abrir a pasta {folder}", ex);
            MessageDialog.Info(this, "Pasta", $"Não foi possível abrir {folder}: {ex.Message}");
        }
    }

    private void MnuViewFolders_Click(object sender, RoutedEventArgs e)
    {
        if (grid.SelectedItem is not LogEntry entry) return;
        CollectSettings();
        new VersionFoldersWindow(this, entry.Version, new[] { false, true }.Select(c => FolderFor(entry, c)).ToList(),
            _analyzer, f => ClosingPart(f, ClosingService.IsCloud(Path.GetFileName(f))).Text).ShowDialog();
    }

    private void MnuCloseLocal_Click(object sender, RoutedEventArgs e) => CloseVersion(cloud: false);
    private void MnuCloseCloud_Click(object sender, RoutedEventArgs e) => CloseVersion(cloud: true);
    private void MnuCleanLocal_Click(object sender, RoutedEventArgs e) => CleanSelected(cloud: false);
    private void MnuCleanCloud_Click(object sender, RoutedEventArgs e) => CleanSelected(cloud: true);

    private void CleanSelected(bool cloud)
    {
        if (grid.SelectedItem is LogEntry entry) CleanVersion(entry, cloud);
    }

    private bool _cleaning;

    /// <summary>
    /// Limpa a pasta Local ou Cloud da versao (tudo, menos comandosCMD). Pede confirmacao mostrando o que vai embora,
    /// trava o projeto contra outro operador e registra o resultado no log.
    /// </summary>
    private async void CleanVersion(LogEntry entry, bool cloud)
    {
        if (_cleaning) return;
        _cleaning = true;
        try { await SafeAsync(() => CleanVersionAsync(entry, cloud), "Limpeza da pasta"); }
        finally { _cleaning = false; }
    }

    private async Task CleanVersionAsync(LogEntry entry, bool cloud)
    {
        CollectSettings();
        var kind = KindName(cloud);
        var folder = FolderFor(entry, cloud);

        if (FolderCleaner.BlockReason(_settings.GenerationRoot, folder) is { } blocked)
        {
            MessageDialog.Info(this, "Limpeza não iniciada", blocked);
            return;
        }
        if (_entries.Any(x => x.Status == BuildStatus.InProgress &&
                              VersionFolders.BaseName(x.Version).Equals(VersionFolders.BaseName(entry.Version), StringComparison.OrdinalIgnoreCase)))
        {
            MessageDialog.Info(this, "Limpeza não iniciada", "Esta versão tem um build em andamento no Jenkins, que escreve nesta pasta. Aguarde terminar.");
            return;
        }
        if (_closing.IsActive(folder))
        {
            MessageDialog.Info(this, "Limpeza não iniciada", $"Há um fechamento na fila ou em andamento nesta pasta ({_closing.ProgressText(folder)}). Aguarde terminar ou cancele.");
            return;
        }

        var plan = await Task.Run(() => FolderCleaner.Plan(folder));
        if (plan.IsEmpty)
        {
            MessageDialog.Info(this, "Limpeza", $"Não há nada para limpar: a pasta {kind} só tem a {ClosingService.CommandsFolder}.");
            return;
        }
        if (!MessageDialog.Confirm(this, "Atenção",
                $"Limpar a pasta {kind} da versão {entry.Version}?{Environment.NewLine}{Environment.NewLine}" +
                $"Pasta: {folder}{Environment.NewLine}" +
                $"Serão apagados {plan.Files} arquivo(s) e {plan.Folders} pasta(s) ({plan.Bytes / 1048576.0:N1} MB).{Environment.NewLine}" +
                $"A pasta {ClosingService.CommandsFolder} é mantida.{Environment.NewLine}{Environment.NewLine}" +
                "Isto não pode ser desfeito."))
            return;

        ProjectLock projectLock;
        try { projectLock = new ProjectLock(folder, "Limpeza").Acquire(); }
        catch (ProjectLockedException ex)
        {
            AppLog.Warn($"Limpeza {kind} bloqueada ({entry.Version}): projeto em uso: {ex.Owner.Describe()}.");
            MessageDialog.Info(this, "Limpeza não iniciada", $"Este projeto está em uso.{Environment.NewLine}{Environment.NewLine}{ex.Owner.Describe()}.{Environment.NewLine}{Environment.NewLine}Aguarde terminar.");
            return;
        }

        CleanResult result;
        try
        {
            AppLog.Info($"Limpeza {kind} iniciada por {Environment.UserName}: {folder} ({plan.Files} arquivo(s), {plan.Folders} pasta(s)).");
            result = await Task.Run(() => FolderCleaner.Clean(folder));
        }
        finally { projectLock.Dispose(); }

        AppLog.Info($"Limpeza {kind} concluida: {entry.Version}, {result.Files} arquivo(s) e {result.Folders} pasta(s) apagados " +
                    $"({result.Bytes / 1048576.0:N1} MB), {result.Failures.Count} falha(s).");
        foreach (var failure in result.Failures) AppLog.Warn($"Limpeza {kind} ({entry.Version}): nao apagou {failure}");

        _closing.Forget(folder);   // a pasta esta vazia: o resultado do fechamento antigo nao vale mais
        RefreshFolderStates(force: true);
        RefreshClosingTexts();

        var text = $"Pasta {kind} limpa: {result.Files} arquivo(s) e {result.Folders} pasta(s) apagados ({result.Bytes / 1048576.0:N1} MB).";
        if (result.Failures.Count > 0)
            text += $"{Environment.NewLine}{Environment.NewLine}Não foi possível apagar {result.Failures.Count} item(ns) (em uso ou sem permissão):{Environment.NewLine}" +
                    string.Join(Environment.NewLine, result.Failures.Take(5)) + (result.Failures.Count > 5 ? Environment.NewLine + "…" : "");
        MessageDialog.Info(this, "Limpeza", text);
    }

    private void MnuCopyLocal_Click(object sender, RoutedEventArgs e) => CopyVersion(cloud: false);
    private void MnuCopyCloud_Click(object sender, RoutedEventArgs e) => CopyVersion(cloud: true);

    /// <summary>Botoes "Fechar Local" / "Fechar Cloud" da linha (so habilitados quando ha o que fechar).</summary>
    private void BtnCloseRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LogEntry entry, Tag: string kind }) return;
        CloseVersion(entry, cloud: kind == "Cloud");
    }

    private void CloseVersion(bool cloud)
    {
        if (grid.SelectedItem is not LogEntry entry) return;
        CloseVersion(entry, cloud);
    }

    private void CloseVersion(LogEntry entry, bool cloud)
    {
        if (BlockedByRole()) return;
        if (entry.Status != BuildStatus.Generated)
        {
            MessageDialog.Info(this, "Monitor SVN", "O fechamento só pode ser feito em versões com status Gerado.");
            return;
        }

        CollectSettings();
        var folder = FolderFor(entry, cloud);
        if (!Directory.Exists(folder))
        {
            MessageDialog.Info(this, "Fechamento não iniciado", $"Pasta não encontrada: {folder}");
            return;
        }
        if (!MessageDialog.Confirm(this, "Atenção",
                $"Iniciar o Fechamento {KindName(cloud)} da versão {entry.Version}?{Environment.NewLine}{Environment.NewLine}" +
                $"Pasta: {folder}{Environment.NewLine}O BAT compacta os arquivos da pasta e remove os originais."))
            return;

        var reason = _closing.Enqueue(folder);
        if (reason is not null)
        {
            MessageDialog.Info(this, "Fechamento não iniciado", reason);
            return;
        }
        AppLog.Info($"Fechamento {KindName(cloud)} iniciado pelo operador: {entry.Version}.");
        RefreshFolderStates(force: true);   // desabilita o botao na hora
        RefreshClosingTexts();
    }

    private void CopyVersion(bool cloud)
    {
        if (grid.SelectedItem is not LogEntry entry) return;
        if (entry.Status != BuildStatus.Generated)
        {
            MessageDialog.Info(this, "Monitor SVN", "A cópia só pode ser feita em versões com status Gerado.");
            return;
        }

        CollectSettings();
        TryOpenCopy(FolderFor(entry, cloud));
    }

    /// <summary>Confere se a copia pode comecar (fechamento, trava de outro operador) e abre a janela de copia.</summary>
    private void TryOpenCopy(string folder)
    {
        var name = Path.GetFileName(folder);
        var cloud = ClosingService.IsCloud(name);
        var title = CopyRules.TitleFor(cloud);

        if (!Directory.Exists(folder))
        {
            MessageDialog.Info(this, title, $"Pasta não encontrada: {folder}");
            return;
        }
        if (_closing.IsActive(folder))
        {
            AppLog.Warn($"{title} bloqueado ({name}): fechamento na fila ou em andamento.");
            MessageDialog.Info(this, title, $"O fechamento desta versão ainda não terminou ({_closing.ProgressText(folder)}). Aguarde concluir.");
            return;
        }
        if (ProjectLock.ReadOwner(folder) is { } owner)
        {
            AppLog.Warn($"{title} bloqueado ({name}): projeto em uso: {owner.Describe()}.");
            MessageDialog.Info(this, title, $"Este projeto está em uso.\n\n{owner.Describe()}.\n\nAguarde terminar para continuar.");
            return;
        }

        var roots = CopyRules.DefaultTargetRoots.Concat(_settings.ExtraCopyTargets)
            .Where(r => !string.IsNullOrWhiteSpace(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var jenkinsUrl = _settings.JenkinsUrl; var jenkinsUser = _settings.JenkinsUser; var jenkinsPass = _settings.Password;
        Func<CancellationToken, Task<IReadOnlyList<string>>>? listJobs = string.IsNullOrWhiteSpace(jenkinsUrl) ? null : async ct =>
        {
            using var jenkins = new JenkinsClient(jenkinsUrl, jenkinsUser, jenkinsPass);
            return await jenkins.ListJobNamesAsync(ct);
        };
        new CopyWindow(this, folder, cloud, roots, _analyzer, listJobs, _ignoredCopies.ToList()).ShowDialog();
    }

    private void MnuCancelClosing_Click(object sender, RoutedEventArgs e)
    {
        if (grid.SelectedItem is not LogEntry entry) return;
        var active = new[] { false, true }.Select(c => FolderFor(entry, c)).Where(_closing.IsActive).ToList();
        if (active.Count == 0)
        {
            MessageDialog.Info(this, "Monitor SVN", "Não há fechamento em andamento ou na fila para esta versão.");
            return;
        }
        var which = string.Join(" e ", active.Select(f => ClosingService.IsCloud(Path.GetFileName(f)) ? "Cloud" : "Local"));
        if (!MessageDialog.Confirm(this, "Atenção",
                $"Cancelar o fechamento ({which})? Os arquivos que ainda não foram compactados ficam na pasta e a versão " +
                "precisará ser fechada de novo."))
            return;
        foreach (var folder in active) _closing.Cancel(folder);
    }

    private void OnClosingFinished(ClosingJob job)
    {
        RefreshFolderStates(force: true);
        RefreshClosingTexts();
        _ = RefreshDestinationsAsync();
        var chained = _chained.Remove(job.ProjectPath);
        if (chained && job.State == ClosingState.Done) _copyPrompts.Enqueue(job.ProjectPath);
        if (job.State == ClosingState.Cancelled) return;

        var ok = job.State == ClosingState.Done;
        var title = $"{job.Title}: {job.Name}";
        var below = ok && job.ZipRecord is { BelowMax: true };
        var text = !ok ? "Fechamento com erro: " + job.Message
            : below ? $"Fechamento concluído, mas gerou {job.ZipRecord!.LastZips} ZIP(s) e esta pasta já gerou {job.ZipRecord.MaxZips}. Confira se falta algum arquivo."
            : "Fechamento concluído.";
        try
        {
            _tray.Visible = true;
            _tray.ShowBalloonTip(10000, title, text,
                ok && !below ? System.Windows.Forms.ToolTipIcon.Info : System.Windows.Forms.ToolTipIcon.Warning);
        }
        catch (Exception ex) { AppLog.Warn("Nao foi possivel mostrar o aviso do fechamento na bandeja.", ex); }
        Record(NoticeKind.Fechamento, ok && !below ? NoticeSeverity.Info : !ok ? NoticeSeverity.Error : NoticeSeverity.Warning, title, text);
        if (!ok && IsVisible) ShowWarning(title + Environment.NewLine + text);
        ProcessCopyPrompts();
    }

    // ---------------------------------------------------------------- menu da grade: Jenkins e copiar

    private static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d is not null)
        {
            if (d is T found) return found;
            d = d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                ? System.Windows.Media.VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);   // ex.: texto (Run) nao e Visual
        }
        return null;
    }

    /// <summary>O menu de contexto age na linha clicada, e nao na que estava selecionada antes.</summary>
    private void Grid_PreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (FindParent<System.Windows.Controls.DataGridRow>(e.OriginalSource as DependencyObject) is { } row)
        {
            if (!row.IsSelected) { grid.SelectedItems.Clear(); row.IsSelected = true; }   // clicar numa linha ja selecionada mantem a selecao multipla
            if (row.Item is LogEntry entry) UpdateVersionMenu(entry);   // liga so o que a versao tem (Local e/ou Cloud)
        }
    }

    private void Grid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ChangedButton != System.Windows.Input.MouseButton.Left) return;
        var source = e.OriginalSource as DependencyObject;
        if (FindParent<System.Windows.Controls.Button>(source) is not null) return;   // seta de expandir/recolher
        if (FindParent<System.Windows.Controls.DataGridRow>(source)?.Item is LogEntry entry) OpenInJenkins(entry);
    }

    private void MnuOpenJenkins_Click(object sender, RoutedEventArgs e)
    {
        if (grid.SelectedItem is LogEntry entry) OpenInJenkins(entry);
    }

    private void OpenInJenkins(LogEntry entry)
    {
        if (entry.Status == BuildStatus.Pending)
        {
            MessageDialog.Info(this, "Monitor SVN", "Esta versão ainda não foi disparada no Jenkins; o job ainda não existe.");
            return;
        }

        CollectSettings();
        var url = JenkinsClient.BuildUrl(_settings.JenkinsUrl, entry.Version, entry.BuildNumber);
        if (url is null)
        {
            MessageDialog.Info(this, "Monitor SVN", "A URL raiz do Jenkins não é um endereço http/https válido.");
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
            AppLog.Info($"Aberto no navegador: {url.AbsoluteUri}");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppLog.Warn($"Nao foi possivel abrir {url.AbsoluteUri} no navegador.", ex);
            MessageDialog.Info(this, "Monitor SVN", "Não foi possível abrir o navegador: " + ex.Message);
        }
    }

    private void MnuCopyRev_Click(object sender, RoutedEventArgs e)
    {
        if (grid.SelectedItem is not LogEntry entry) return;
        try
        {
            Clipboard.SetText(entry.Revision);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // outro programa estava segurando a area de transferencia
            MessageDialog.Info(this, "Monitor SVN", "Não foi possível acessar a área de transferência. Tente de novo.");
        }
    }

    private async void MnuReprocess_Click(object sender, RoutedEventArgs e) =>
        await SafeAsync(ReprocessSelectedAsync, "Reprocessar");

    private async Task ReprocessSelectedAsync()
    {
        if (grid.SelectedItem is not LogEntry entry) return;
        if (BlockedByRole()) return;
        if (_running)
        {
            MessageDialog.Info(this, "Monitor SVN", "Há uma verificação em andamento. Aguarde ela terminar para reprocessar.");
            return;
        }
        if (entry.Status == BuildStatus.InProgress &&
            !MessageDialog.Confirm(this, "Atenção",
                $"A r{entry.Revision} ({entry.Version}) ainda consta como em andamento. " +
                "Só reprocesse se o build travou ou foi perdido no Jenkins. Disparar de novo?"))
            return;

        _running = true;
        btnRun.IsEnabled = false;
        try
        {
            CollectSettings();
            AppLog.Info($"Reprocessar solicitado: r{entry.Revision} ({entry.Version}).");
            var messages = await _service.ReprocessAsync(entry, _settings, CancellationToken.None);
            foreach (var m in messages) AppLog.Warn(m);
            if (messages.Count > 0) ShowWarning(string.Join(Environment.NewLine, messages));
        }
        catch (Exception ex)
        {
            AppLog.Error($"Reprocessar r{entry.Revision} falhou.", ex);
            ShowWarning(ex.Message);
        }
        finally
        {
            btnRun.IsEnabled = true;
            _running = false;
            RefreshGrid();
            SaveEntriesSafe();
        }
    }

    private void MnuDelete_Click(object sender, RoutedEventArgs e)
    {
        if (grid.SelectedItem is not LogEntry entry) return;
        if (entry.Status != BuildStatus.Error)
        {
            MessageDialog.Info(this, "Monitor SVN", "Só é possível excluir registros com erro.");
            return;
        }

        if (!MessageDialog.Confirm(this, "Atenção", $"Excluir o registro r{entry.Revision} ({entry.Version})?")) return;

        entry.Dismissed = true;
        AppLog.Info($"Registro excluido pelo operador: r{entry.Revision} ({entry.Version}, {entry.Author}).");
        RefreshGrid();
        SaveAll();
        ShowUndo(entry);
    }

    /// <summary>Reagrupa por versao (mais antigo primeiro, os demais recuados) e atualiza a grade.</summary>
    private void RefreshGrid()
    {
        if (_view is null) return;
        _grouping.Rebuild(_entries.Where(e => !e.Dismissed));
        _unresolved = ErrorResolution.Apply(_entries);   // antes do filtro: ele usa ResolvedBy
        ApplyNextSteps();
        DetectNew();
        _view.Refresh();
        UpdateChips();
        UpdateEmptyText();
        UpdateFilterUi();
        UpdateScanState();
        UpdateDetail();
        UpdateStatusBar();
    }

    private ListChip _chip = ListChip.All;
    private bool _errorsOnly => _chip == ListChip.Errors;
    private (int Unresolved, int Resolved) _unresolved;

    private void UpdateEmptyText() => lblEmpty.Text = UiText.EmptyList(_errorsOnly, _search.IsActive,
        configured: !string.IsNullOrWhiteSpace(_settings.SvnUrl) && _dirs.Count > 0, anyHistory: _entries.Any(e => !e.Dismissed));

    private void StErrors_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        _chip = _chip == ListChip.Errors ? ListChip.All : ListChip.Errors;
        RefreshGrid();
    }

    private static readonly ListChip[] ChipOrder = { ListChip.Errors, ListChip.Ddl, ListChip.Running, ListChip.Pending, ListChip.Ready, ListChip.All };

    private static string ChipBrush(ListChip chip) => chip switch
    {
        ListChip.Errors => "DangerBrush",
        ListChip.Ddl => "WarningBrush",
        ListChip.Running => "PrimaryBrush",
        ListChip.Ready => "SuccessBrush",
        ListChip.Pending => "TextMutedBrush",
        _ => "TextBrush",
    };

    /// <summary>Monta os cartoes de "o que precisa de voce" (Erros, DDL, Em andamento, Pendentes, Prontos, Todos), cada um com a contagem; clicar filtra.</summary>
    private void UpdateChips()
    {
        chipBar.Children.Clear();
        foreach (var chip in ChipOrder)
        {
            var n = ListFilter.Count(_entries, chip);
            var on = chip == _chip;
            var count = new System.Windows.Controls.TextBlock { Text = n.ToString("N0"), FontSize = 18, FontWeight = FontWeights.SemiBold };
            count.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, n == 0 && chip != ListChip.All ? "TextMutedBrush" : ChipBrush(chip));
            var label = new System.Windows.Controls.TextBlock { Text = (on ? "✓ " : "") + ListFilter.Label(chip), FontSize = 12.5, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal };
            label.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, on ? "PrimaryBrush" : "TextMutedBrush");
            var stack = new System.Windows.Controls.StackPanel();
            stack.Children.Add(count);
            stack.Children.Add(label);
            var b = new System.Windows.Controls.Button
            {
                Content = stack, MinWidth = 128, Height = 56, MinHeight = 0, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 8, 6),
                BorderThickness = new Thickness(1), HorizontalContentAlignment = HorizontalAlignment.Left,
                Tag = chip,
                ToolTip = on ? "Clique para voltar a mostrar tudo" : $"Mostrar só: {ListFilter.Label(chip)} (de todos os dias)",
            };
            System.Windows.Automation.AutomationProperties.SetName(b, $"Filtro {ListFilter.Label(chip)}: {n} {(on ? "(ativo)" : "")}".Trim());
            b.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, on ? "PrimarySoftBrush" : "SurfaceBrush");
            b.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, on ? "PrimaryBrush" : "BorderBrush");
            b.Click += (_, _) =>
            {
                _chip = _chip == chip ? ListChip.All : chip;
                RefreshGrid();
            };
            chipBar.Children.Add(b);
        }
    }

    // ---------------------------------------------------------------- filtros, contagem e estado da lista

    private bool _filterUiPending;

    private bool AnyListFilter => _chip != ListChip.All || _search.IsActive || dtpFilter.SelectedDate?.Date != DateTime.Today;

    /// <summary>Contagem "N de M", aviso do que esta valendo, botao Limpar filtros e estado vazio com saida.</summary>
    private void UpdateFilterUi()
    {
        var total = _entries.Count(e => !e.Dismissed);
        lblCount.Text = MonitorView.Count(grid.Items.Count, total);
        lblCount.ToolTip = "Linhas visíveis agora, do total de registros (commits recolhidos num grupo não aparecem na contagem)";
        btnClearFilters.Visibility = AnyListFilter ? Visibility.Visible : Visibility.Collapsed;
        MarkDay();
        btnEmptyClear.Visibility = AnyListFilter && grid.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        btnEmptyAll.Visibility = grid.Items.Count == 0 && dtpFilter.SelectedDate is not null && !_search.IsActive && _entries.Any(en => !en.Dismissed)
            ? Visibility.Visible : Visibility.Collapsed;
        var hint = _search.IsActive ? "Buscando em todos os dias: o filtro de data não vale enquanto houver busca. Esc limpa o campo."
            : _chip != ListChip.All ? $"Filtro \"{ListFilter.Label(_chip)}\": " + (_dayPicked ? "só o dia escolhido (use Todos os dias para ver todos)." : "mostra todos os dias; escolha Hoje ou Ontem para restringir.") + " Clique no cartão de novo para voltar."
            : null;
        lblSearchHint.Text = hint ?? "";
        lblSearchHint.Visibility = hint is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Marca com ✓ e fundo suave o botão do dia que está valendo (só aparência).</summary>
    private void MarkDay()
    {
        var dayIgnored = _search.IsActive || (_chip != ListChip.All && !_dayPicked);
        var d = dtpFilter.SelectedDate?.Date;
        MarkOn(btnToday, !dayIgnored && d == DateTime.Today, "Hoje");
        MarkOn(btnYesterday, !dayIgnored && d == DateTime.Today.AddDays(-1), "Ontem");
        MarkOn(btnAllDays, !dayIgnored && d is null, "Todos os dias");
    }

    private static void MarkOn(System.Windows.Controls.Button b, bool on, string text)
    {
        b.Content = on ? "✓ " + text : text;
        if (on)
        {
            b.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "PrimarySoftBrush");
            b.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "PrimaryBrush");
        }
        else
        {
            b.ClearValue(System.Windows.Controls.Control.BackgroundProperty);
            b.ClearValue(System.Windows.Controls.Control.BorderBrushProperty);
        }
    }

    private void ClearListFilters()
    {
        _chip = ListChip.All;
        txtSearch.Clear();
        dtpFilter.SelectedDate = DateTime.Today;
        _dayPicked = false;
        RefreshGrid();
    }

    private void BtnClearFilters_Click(object sender, RoutedEventArgs e) => ClearListFilters();

    private void BtnDay_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string kind }) return;
        dtpFilter.SelectedDate = kind switch { "today" => DateTime.Today, "yesterday" => DateTime.Today.AddDays(-1), _ => null };
        _dayPicked = true;   // com um cartao ativo, o dia escolhido passa a valer (antes o cartao olhava sempre todos os dias)
        RefreshGrid();
    }

    /// <summary>O usuario escolheu um dia (botoes Hoje/Ontem/Todos ou o calendario) desde a ultima limpeza dos filtros.</summary>
    private bool _dayPicked;

    private bool _compactRows;

    /// <summary>Menu "Colunas": mostra ou oculta colunas e liga o modo de linhas compactas (so a aparencia; nada e gravado).</summary>
    private void BtnColumns_Click(object sender, RoutedEventArgs e)
    {
        var menu = new System.Windows.Controls.ContextMenu { PlacementTarget = btnColumns, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var col in grid.Columns)
        {
            if (col.Header is not string name || name.Length == 0 || name == "Revisão") continue;
            var c = col;
            var item = new System.Windows.Controls.MenuItem { Header = name, IsCheckable = true, IsChecked = c.Visibility == Visibility.Visible, StaysOpenOnClick = true };
            item.Click += (_, _) => c.Visibility = item.IsChecked ? Visibility.Visible : Visibility.Collapsed;
            menu.Items.Add(item);
        }
        menu.Items.Add(new System.Windows.Controls.Separator());
        var compact = new System.Windows.Controls.MenuItem { Header = "Linhas compactas", IsCheckable = true, IsChecked = _compactRows, StaysOpenOnClick = true };
        compact.Click += (_, _) => { _compactRows = compact.IsChecked; grid.RowHeight = _compactRows ? 30 : 38; };
        menu.Items.Add(compact);
        menu.IsOpen = true;
    }

    private void BtnTools_Click(object sender, RoutedEventArgs e)
    {
        if (btnTools.ContextMenu is not { } menu) return;
        menu.PlacementTarget = btnTools;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    // ---------------------------------------------------------------- estado da varredura, proximo passo, novos

    private void UpdateScanState() =>
        lblScanState.Text = MonitorView.ScanState(DateTime.Now, _lastRun, _settings.ScanIntervalMinutes, _running, _role.IsMonitor);

    private void ApplyNextSteps()
    {
        foreach (var e in _entries) e.NextStep = e.Dismissed ? "" : MonitorView.NextStep(e);
    }

    private readonly HashSet<LogEntry> _known = new(ReferenceEqualityComparer.Instance);
    private bool _knownReady;

    /// <summary>Marca como "novas" as linhas que apareceram depois de a janela abrir (destaque por 5 minutos).</summary>
    private void DetectNew()
    {
        var now = DateTime.Now;
        foreach (var e in _entries)
        {
            if (e.Dismissed || !_known.Add(e)) continue;
            if (!_knownReady) continue;   // o historico que ja existia ao abrir nao e "novo"
            e.DetectedAt = now;
            e.IsNew = true;
        }
        _knownReady = true;
    }

    private void ExpireNew()
    {
        var now = DateTime.Now;
        foreach (var e in _entries.Where(x => x.IsNew)) if (!MonitorView.IsNew(e.DetectedAt, now)) e.IsNew = false;
    }

    private void BtnNextStep_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LogEntry entry } fe) return;
        switch (entry.NextStep)
        {
            case MonitorView.StepCopy:
                grid.SelectedItem = entry;
                var local = DestinationCheck.IsReady(entry, false);
                var cloud = DestinationCheck.IsReady(entry, true);
                if (local && cloud) OpenActionsMenu(entry, fe); else CopyVersion(cloud: cloud);
                break;
            case MonitorView.StepReprocess:
                grid.SelectedItem = entry;
                MnuReprocess_Click(sender, e);
                break;
            case MonitorView.StepClose:
                BtnCloseShortcut_Click(sender, e);
                break;
        }
    }

    // ---------------------------------------------------------------- desfazer exclusao

    private LogEntry? _undoEntry;
    private readonly DispatcherTimer _undoTimer = new() { Interval = TimeSpan.FromSeconds(12) };

    private void ShowUndo(LogEntry entry)
    {
        _undoEntry = entry;
        btnUndo.Visibility = Visibility.Visible;
        lblInfo.Text = $"Registro r{entry.Revision} excluído da lista.";
        _undoTimer.Stop();
        _undoTimer.Tick -= UndoExpired;
        _undoTimer.Tick += UndoExpired;
        _undoTimer.Start();
    }

    private void UndoExpired(object? sender, EventArgs e)
    {
        _undoTimer.Stop();
        _undoEntry = null;
        btnUndo.Visibility = Visibility.Collapsed;
    }

    private void BtnUndo_Click(object sender, RoutedEventArgs e)
    {
        if (_undoEntry is not { } entry) return;
        entry.Dismissed = false;
        AppLog.Info($"Exclusao desfeita pelo operador: r{entry.Revision} ({entry.Version}).");
        UndoExpired(null, EventArgs.Empty);
        RefreshGrid();
        SaveAll();
        lblInfo.Text = $"Registro r{entry.Revision} de volta à lista.";
    }

    // ---------------------------------------------------------------- varias linhas selecionadas (so copiar e abrir)

    private List<LogEntry> SelectedEntries => grid.SelectedItems.OfType<LogEntry>().ToList();

    private void MnuCopyRevs_Click(object sender, RoutedEventArgs e)
    {
        var sel = SelectedEntries;
        if (sel.Count == 0) return;
        try
        {
            Clipboard.SetText(string.Join(", ", sel.Select(x => x.Revision)));
            lblInfo.Text = $"{sel.Count} revisões copiadas.";
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            MessageDialog.Info(this, "Monitor SVN", "Não foi possível acessar a área de transferência. Tente de novo.");
        }
    }

    /// <summary>Abre no navegador a pagina de cada versao selecionada (uma vez por versao, no maximo 8).</summary>
    private void MnuOpenJenkinsAll_Click(object sender, RoutedEventArgs e)
    {
        var distinct = SelectedEntries.Where(x => x.Status != BuildStatus.Pending).GroupBy(x => x.Version).Select(g => g.First()).ToList();
        if (distinct.Count == 0) { MessageDialog.Info(this, "Monitor SVN", "Nenhuma das versões selecionadas foi disparada no Jenkins ainda."); return; }
        if (distinct.Count > 8 && !MessageDialog.Confirm(this, "Atenção", $"Abrir {distinct.Count} páginas no navegador? Serão abertas só as 8 primeiras.")) return;
        foreach (var entry in distinct.Take(8)) OpenInJenkins(entry);
    }

    /// <summary>Com varias linhas selecionadas, o menu mostra so copiar e abrir; fechar, copiar para a rede, limpar e reprocessar ficam para uma linha por vez.</summary>
    private void ApplyMultiSelectionToMenu()
    {
        if (grid.ContextMenu is not { } menu) return;
        var multi = grid.SelectedItems.Count > 1;
        mnuCopyRevs.Visibility = mnuOpenJenkinsAll.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
        if (!multi) return;
        foreach (var item in menu.Items.OfType<System.Windows.Controls.MenuItem>())
        {
            item.IsEnabled = item == mnuCopyRevs || item == mnuOpenJenkinsAll;
            if (!item.IsEnabled) item.ToolTip = "Disponível com uma linha só selecionada";
        }
    }

    /// <summary>Abre o menu de acoes da linha (o mesmo do botao direito), ancorado no elemento dado.</summary>
    private void OpenActionsMenu(LogEntry entry, FrameworkElement anchor)
    {
        grid.SelectedItem = entry;
        UpdateVersionMenu(entry);
        var menu = grid.ContextMenu;
        if (menu is null) return;
        menu.PlacementTarget = anchor;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void BtnActions_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LogEntry entry } fe) OpenActionsMenu(entry, fe);
    }

    /// <summary>Atalho "Fechar": fecha a unica pasta aberta; com Local e Cloud abertas, deixa escolher no menu.</summary>
    private void BtnCloseShortcut_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LogEntry entry } fe) return;
        if (entry.CanCloseLocal && entry.CanCloseCloud) OpenActionsMenu(entry, fe);
        else if (entry.CanCloseLocal || entry.CanCloseCloud) CloseVersion(entry, cloud: entry.CanCloseCloud);
    }

    /// <summary>Enter ou Espaço na linha selecionada abre o menu de ações.</summary>
    private void Grid_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is not (System.Windows.Input.Key.Enter or System.Windows.Input.Key.Space)) return;
        if (e.OriginalSource is System.Windows.Controls.Button) return;   // deixa o botao focado agir
        if (grid.SelectedItem is not LogEntry entry) return;
        if (grid.ItemContainerGenerator.ContainerFromItem(entry) is not FrameworkElement row) return;
        e.Handled = true;
        OpenActionsMenu(entry, row);
    }

    private void Grid_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) => UpdateDetail();

    private string _detailLabel = "Detalhe do erro";

    /// <summary>Painel sob a grade: detalhe do erro (se a linha e um erro) ou linha do tempo e situacao da versao selecionada.</summary>
    private void UpdateDetail()
    {
        var sel = SelectedEntries;
        if (sel.Count > 1)
        {
            lblDetail.Text = $"{sel.Count} linhas selecionadas: " + string.Join(", ", sel.Take(10).Select(x => "r" + x.Revision)) + (sel.Count > 10 ? $" … (+{sel.Count - 10})" : "") +
                             Environment.NewLine + "Com várias linhas, o botão direito copia as revisões ou abre as versões no Jenkins. Fechar, copiar para a rede e limpar ficam para uma linha por vez.";
            detailPanel.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "SurfaceAltBrush");
            btnCopyDetail.Visibility = Visibility.Collapsed;
            detailPanel.Visibility = Visibility.Visible;
            return;
        }
        btnCopyDetail.Visibility = Visibility.Visible;
        if (grid.SelectedItem is LogEntry { Status: BuildStatus.Error } err)
        {
            lblDetail.Text = ErrorResolution.Describe(err);
            _detailLabel = "Detalhe do erro";
            detailPanel.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "DangerSoftBrush");
            detailPanel.Visibility = Visibility.Visible;
        }
        else if (grid.SelectedItem is LogEntry entry)
        {
            lblDetail.Text = MonitorView.Timeline(entry);
            _detailLabel = "Situação da versão";
            detailPanel.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "SurfaceAltBrush");
            detailPanel.Visibility = Visibility.Visible;
        }
        else detailPanel.Visibility = Visibility.Collapsed;
    }

    private static string AppVersion() => AppInfo.Version;

    private string? _updateAvailable, _updatePath, _updateNoticed;

    /// <summary>Procura um MonitorSVN.exe mais novo na pasta de atualizacao e mostra o aviso no rodape. So le; nunca copia nem executa.</summary>
    private async Task CheckUpdateAsync()
    {
        try
        {
            var found = await AppInfo.FindNewerAsync(_settings.UpdateFolder, AppInfo.Version, TimeSpan.FromSeconds(10), CancellationToken.None);
            _updateAvailable = found?.Latest.ToString();
            _updatePath = found?.Path;
            stUpdate.Visibility = found is null ? Visibility.Collapsed : Visibility.Visible;
            if (found is null) return;
            stUpdate.Text = $"Nova versão v{_updateAvailable}";
            stUpdate.ToolTip = $"Há uma versão mais nova em {_updatePath}. Clique para ver detalhes.";
            if (_updateNoticed != _updateAvailable)
            {
                _updateNoticed = _updateAvailable;
                Record(NoticeKind.Monitor, NoticeSeverity.Info, "Nova versão do Monitor SVN",
                    $"A versão v{_updateAvailable} está em {_updatePath} (esta é a v{AppInfo.Version}). Feche o app e copie o arquivo novo.");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Warn("Nao foi possivel verificar a versao nova.", ex);
        }
    }

    private string _ddlText = "DDL: aguardando";
    private string _ddlBrush = "TextMutedBrush";

    private void SetDdlStatus(string text, string brushKey)
    {
        _ddlText = text;
        _ddlBrush = brushKey;
        UpdateStatusBar();
    }

    /// <summary>Atualiza os indicadores do rodape: builds em andamento, erros, DDL, papel da instancia.</summary>
    private void UpdateStatusBar()
    {
        var live = _entries.Where(e => !e.Dismissed).ToList();
        var running = live.Count(e => e.Status == BuildStatus.InProgress);
        var errors = _unresolved.Unresolved;
        stBuilds.Text = running > 0 ? $"Em andamento: {running}" : "Sem build em andamento";
        stErrors.Text = (errors > 0 ? $"Erros sem solução: {errors}" : "Sem erros pendentes") + (_errorsOnly ? " ✕" : "");
        stErrors.ToolTip = (_errorsOnly ? "Mostrando só os erros sem solução, de todos os dias. Clique para voltar à lista normal."
                                        : "Erros de geração ainda sem uma revisão posterior que tenha gerado com sucesso. Clique para ver só eles.") +
                           (_unresolved.Resolved > 0 ? $"{Environment.NewLine}Já resolvidos (revisão posterior gerou): {_unresolved.Resolved}." : "");
        stErrors.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, errors > 0 ? "DangerBrush" : "TextMutedBrush");
        stErrors.FontWeight = errors > 0 ? FontWeights.SemiBold : FontWeights.Normal;
        stDdl.Text = _ddlText;
        stDdl.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, _ddlBrush);
        var unread = _notices.Unread;
        stNotices.Text = unread > 0 ? $"Avisos: {unread} novo(s)" : "Sem avisos novos";
        stNotices.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
            _notices.WorstUnread switch { NoticeSeverity.Error => "DangerBrush", NoticeSeverity.Warning => "WarningBrush", _ => "TextMutedBrush" });
        stNotices.FontWeight = unread > 0 ? FontWeights.SemiBold : FontWeights.Normal;
        stMode.Text = _role.Enabled && !_role.IsMonitor ? "Somente leitura" : "Monitorando";
    }

    private void StNotices_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => MnuAvisos_Click(sender, new RoutedEventArgs());

    // ---------------------------------------------------------------- aba Configuracoes: "Testar conexao"

    private void ShowTest(System.Windows.Controls.TextBlock target, ConnectionTestResult r)
    {
        target.Text = (r.Ok ? "✓ " : "✗ ") + r.Message;
        UpdateBadge(target, r);
        target.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, r.Ok ? "SuccessBrush" : "DangerBrush");
    }

    /// <summary>Roda um teste de conexao sem travar a tela e mostra o resultado ao lado do botao. Nunca altera nada.</summary>
    private async Task RunTestAsync(System.Windows.Controls.Button button, System.Windows.Controls.TextBlock target, Func<CancellationToken, Task<ConnectionTestResult>> test)
    {
        CollectSettings();   // testa o que esta na tela agora, mesmo sem ter salvo
        button.IsEnabled = false;
        target.Text = "Testando…";
        target.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "TextMutedBrush");
        var userCts = BeginTests();
        _testWatch[target] = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(userCts.Token);
            cts.CancelAfter(TimeSpan.FromSeconds(90));
            ShowTest(target, await test(cts.Token));
        }
        catch (OperationCanceledException) when (userCts.IsCancellationRequested) { ShowTest(target, ConnectionTestResult.Fail("cancelado.")); }
        catch (OperationCanceledException) { ShowTest(target, ConnectionTestResult.Fail("sem resposta (tempo esgotado).")); }
        catch (Exception ex)
        {
            AppLog.Warn("Teste de conexao falhou.", ex);
            ShowTest(target, ConnectionTestResult.Fail(ex.Message));
        }
        finally { button.IsEnabled = true; EndTests(); }
    }

    private async void BtnTestSvn_Click(object sender, RoutedEventArgs e) =>
        await SafeAsync(() => RunTestAsync(btnTestSvn, txtSvnTest, ct => ConnectionTester.TestSvnAsync(_settings, ct)), "Teste do SVN");

    private async void BtnTestJenkins_Click(object sender, RoutedEventArgs e) =>
        await SafeAsync(() => RunTestAsync(btnTestJenkins, txtJenkinsTest, ct => ConnectionTester.TestJenkinsAsync(_settings, ct)), "Teste do Jenkins");

    private async void BtnTestMySql_Click(object sender, RoutedEventArgs e) =>
        await SafeAsync(() => RunTestAsync(btnTestMySql, txtMySqlTest, ct => ConnectionTester.TestMySqlAsync(_settings, ct)), "Teste do MySQL");

    private async void BtnTestDiario_Click(object sender, RoutedEventArgs e) =>
        await SafeAsync(() => RunTestAsync(btnTestDiario, txtDiarioTest, ct => ConnectionTester.TestDiarioAsync(_settings, ct)), "Teste do Diário");

    private async void BtnTestFolders_Click(object sender, RoutedEventArgs e) =>
        await SafeAsync(() => RunTestAsync(btnTestFolders, txtFoldersTest, _ =>
        {
            var root = ConnectionTester.TestFolder("Pasta raiz de geração", _settings.GenerationRoot, required: true);
            var control = ConnectionTester.TestFolder("Pasta de controle", _settings.ControlFolder, required: false);
            var update = ConnectionTester.TestFolder("Pasta de atualização", _settings.UpdateFolder, required: false);
            return Task.FromResult(new ConnectionTestResult(root.Ok && control.Ok && update.Ok, $"{root.Message} {control.Message} {update.Message}"));
        }), "Teste das pastas");

    private void MnuAvisos_Click(object sender, RoutedEventArgs e) =>
        OpenSingle(ref _noticesWin, () => new NoticesWindow(this, _notices, OpenDdlForReq));

    /// <summary>Abre a Conferencia de DDL ja explicando o req (acao de um aviso de DDL).</summary>
    private void OpenDdlForReq(int req)
    {
        CollectSettings();
        OpenSingle(ref _ddlWin, () => new DdlWindow(this, _settings, _store.Folder));
        if (_ddlWin is DdlWindow w) w.ExplainReq(req);
    }

    private void PendingDdl_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LogEntry { PendingDdlReq: > 0 } entry }) OpenDdlForReq(entry.PendingDdlReq);
    }

    /// <summary>
    /// Marca com "!" as versoes que ainda tem req com script DDL nao aplicado (le o estado do monitor; so leitura). A linha-pai de um
    /// grupo herda a marca dos commits do mesmo grupo.
    /// </summary>
    private async Task RefreshPendingDdlAsync()
    {
        try
        {
            var t = await DdlWatch.TrackingAsync(_store.Folder, CancellationToken.None);
            var byFolder = t.Pending.GroupBy(w => global::DdlMonitor.Database.VersionDatabaseMapper.LastSegment(w.Folder), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            // exato por revisao: so a linha cujo commit tem o req pendente recebe o "!"
            var own = new Dictionary<LogEntry, List<global::DdlMonitor.State.WatchItem>>();
            foreach (var e in _entries)
                if (byFolder.TryGetValue(e.Version, out var items))
                {
                    var rev = e.Revision.TrimStart('r', 'R');
                    var mine = items.Where(w => w.Revision.ToString() == rev).ToList();
                    if (mine.Count > 0) own[e] = mine;
                }

            string Tip(IEnumerable<global::DdlMonitor.State.WatchItem> items, string prefix)
            {
                var distinct = items.GroupBy(w => (w.Req, w.Revision)).Select(g => g.First()).OrderBy(w => w.Req).ToList();
                return prefix + string.Join(Environment.NewLine, distinct.Select(w =>
                           $"Req {w.Req} (r{w.Revision}) em {w.PendingDatabase}: {string.Join(", ", w.PendingObjects)}")) +
                       Environment.NewLine + "Clique para abrir a Conferência de DDL.";
            }

            foreach (var e in _entries)
            {
                if (own.TryGetValue(e, out var mine))
                {
                    e.PendingDdlInherited = false;
                    e.PendingDdlReq = mine.OrderBy(w => w.Req).First().Req;
                    e.PendingDdlTip = Tip(mine, "Esta revisão tem script DDL ainda não aplicado:" + Environment.NewLine);
                    continue;
                }
                // linha-pai de um grupo: avisa (em tom mais fraco) que outra revisao do grupo tem script pendente
                var fromChildren = e.HasChildren
                    ? _entries.Where(c => c.IsChild && c.Version == e.Version && c.Timestamp.Date == e.Timestamp.Date && own.ContainsKey(c))
                              .SelectMany(c => own[c]).ToList()
                    : [];
                if (fromChildren.Count > 0)
                {
                    e.PendingDdlInherited = true;
                    e.PendingDdlReq = fromChildren.OrderBy(w => w.Req).First().Req;
                    e.PendingDdlTip = Tip(fromChildren, "Outras revisões deste grupo têm script DDL ainda não aplicado (expanda para ver quais):" + Environment.NewLine);
                }
                else { e.PendingDdlInherited = false; e.PendingDdlTip = ""; e.PendingDdlReq = 0; }
            }
            UpdateChips();
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Nao foi possivel marcar as versoes com DDL pendente.", ex);
        }
    }

    private void StDdl_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => MnuDdl_Click(sender, new RoutedEventArgs());
    private void StVersion_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => BtnAbout_Click(sender, new RoutedEventArgs());

    // Janela estreita: esconde as colunas de menor prioridade (horarios) em vez de forcar rolagem horizontal.
    private void Grid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var w = grid.ActualWidth;
        foreach (var c in grid.Columns)
        {
            var h = c.Header as string;
            if (h == "Geração") c.Visibility = w >= 1250 ? Visibility.Visible : Visibility.Collapsed;
            else if (h == "Destino") c.Visibility = w >= 1100 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void BtnToggleGroup_Click(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not LogEntry entry) return;
        _grouping.Toggle(entry);
        RefreshGrid();
    }

    // MinHeight (e nao Height): com a janela grande a lista de diretorios absorve o espaco livre; com a janela baixa o
    // conteudo cresce ate o tamanho natural e o painel rola. Uma altura fixa cortava o fim (Ignorar commits de).
    private void LeftScroll_SizeChanged(object sender, SizeChangedEventArgs e) =>
        leftContent.MinHeight = leftScroll.ActualHeight;

    private void TxtSearch_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_view is null) return;
        _search = new LogSearch(txtSearch.Text);
        RefreshGrid();
    }

    private void TxtSearch_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape) txtSearch.Clear();
    }

    private void DtpFilter_Changed(object? sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        _dayPicked = true;
        RefreshGrid();
    }

    private void ShowWarning(string text)
    {
        lblWarn.Text = text;
        warnBanner.Visibility = Visibility.Visible;
    }

    // ---------------------------------------------------------------- bandeja do sistema

    private void InitTray()
    {
        _tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        _tray.Text = "Monitor SVN";
        _tray.DoubleClick += (_, _) => RestoreFromTray();
        _tray.BalloonTipClicked += (_, _) => RestoreFromTray();
        // janela aberta: o ícone só existia para mostrar o balão
        _tray.BalloonTipClosed += (_, _) => { if (IsVisible) _tray.Visible = false; };

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Abrir Monitor SVN", null, (_, _) => RestoreFromTray());
        menu.Items.Add("Abrir pasta de logs", null, (_, _) => OpenLogFolder());
        _tray.ContextMenuStrip = menu;
    }

    private static void OpenLogFolder()
    {
        try
        {
            Directory.CreateDirectory(AppLog.Folder);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppLog.Folder) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            AppLog.Warn("Nao foi possivel abrir a pasta de logs.", ex);
        }
    }

    /// <summary>Chamado quando o usuario tenta abrir o app de novo: mostra esta janela (mesmo se estiver na bandeja).</summary>
    public void ShowFromAnotherInstance()
    {
        RestoreFromTray();
        Topmost = true;    // truque para vir a frente mesmo sem foco; volta ao normal em seguida
        Topmost = false;
    }

    private void HideToTray()
    {
        Hide();
        _tray.Visible = true;
        _tray.ShowBalloonTip(2000, "Monitor SVN", "O monitoramento continua em segundo plano.",
            System.Windows.Forms.ToolTipIcon.Info);
    }

    private void RestoreFromTray()
    {
        _tray.Visible = false;
        Show();
        WindowState = WindowState.Normal;
        Activate();
        ProcessCopyPrompts();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        var open = new[] { _scriptsWin, _consultaWin, _ddlWin, _noticesWin }.Where(w => w is { IsLoaded: true }).Select(w => w!).ToList();
        if (open.Count > 0)
        {
            var names = string.Join(" e ", open.Select(w => $"\"{w.Title}\""));
            if (!MessageDialog.Confirm(this, "Atenção",
                    $"A(s) tela(s) {names} está(ão) aberta(s). Fechar tudo e sair? Uma varredura em andamento será cancelada."))
            {
                e.Cancel = true;
                return;
            }
            foreach (var w in open) w.Close();
        }
        if (_closing.ActiveCount > 0)
        {
            if (!MessageDialog.Confirm(this, "Atenção",
                    $"Há {_closing.ActiveCount} fechamento(s) em andamento ou na fila. Sair cancela todos, e as versões " +
                    "precisarão ser fechadas de novo. Deseja sair mesmo assim?"))
            {
                e.Cancel = true;
                return;
            }
            _closing.CancelAll();
            Thread.Sleep(1500);   // tempo de o BAT e seus filhos serem encerrados e as travas soltas
        }
        AppLog.Info("Fechando a janela principal.");
        SaveAll();
        _role.Release();
        _closingTimer.Stop();
        _tray.Visible = false;
        _tray.Dispose();
    }
}
