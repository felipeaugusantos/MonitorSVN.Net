using System.Collections.ObjectModel;
using MonitorSVN.Models;

namespace MonitorSVN.Services;

/// <summary>Um ciclo completo: le o SVN, atualiza o historico, dispara os builds pendentes e acompanha o resultado.</summary>
public sealed class MonitorService
{
    /// <summary>Por quantos dias o historico fica guardado (alimenta a tela Resumo).</summary>
    public const int HistoryDays = 90;

    public const string DoneFile = "concluido.txt";
    public const string ErrorFile = "erro.txt";

    private readonly ObservableCollection<LogEntry> _entries;

    private readonly Func<AppSettings, JenkinsClient>? _jenkinsFactory;

    /// <summary>Um build da versao foi disparado (novo commit ou reprocessar): o que se sabia do fechamento dela deixou de valer.</summary>
    public event Action<LogEntry>? BuildTriggered;

    /// <param name="jenkinsFactory">Usado nos testes: devolve um JenkinsClient com Jenkins de mentira.</param>
    public MonitorService(ObservableCollection<LogEntry> entries) => _entries = entries;

    public MonitorService(ObservableCollection<LogEntry> entries, Func<JenkinsClient> jenkinsFactory) : this(entries) =>
        _jenkinsFactory = _ => jenkinsFactory();

    /// <summary>Maximo de dias que a varredura volta no tempo (cobre fins de semana, feriados e ferias curtas).</summary>
    public const int CatchUpDays = 7;

    /// <summary>
    /// Primeiro dia a consultar no SVN: o dia da ultima varredura completa, limitado a <see cref="CatchUpDays"/>.
    /// Assim os commits feitos com o monitor fechado (ex.: sabado e domingo) sao pegos na proxima varredura, e os
    /// entre a ultima verificacao do dia e a meia-noite nao se perdem. Sem varredura anterior, so hoje.
    /// </summary>
    public static DateOnly ScanStart(DateTime? lastScan, DateOnly today)
    {
        if (lastScan is not { } last) return today;
        var day = DateOnly.FromDateTime(last);
        var oldest = today.AddDays(-CatchUpDays);
        if (day < oldest) return oldest;
        return day > today ? today : day;
    }

    /// <summary>Commits recentes o bastante para ainda gerar build (ate <see cref="CatchUpDays"/> dias).</summary>
    public static bool IsRecent(LogEntry e, DateOnly today) =>
        DateOnly.FromDateTime(e.Timestamp) >= today.AddDays(-CatchUpDays);

    /// <returns>Mensagens de problemas ocorridos (vazio quando tudo correu bem).</returns>
    public async Task<List<string>> RunAsync(AppSettings settings, IProgress<string>? progress, CancellationToken ct)
    {
        var messages = new List<string>();
        var startedAt = DateTime.Now;
        var today = DateOnly.FromDateTime(startedAt);
        var since = ScanStart(settings.LastScan, today);

        foreach (var old in _entries.Where(e => e.Timestamp.Date < DateTime.Today.AddDays(-HistoryDays)).ToList())
            _entries.Remove(old);

        var svn = new SvnClient(settings.SvnExecutable);
        var allOk = true;
        foreach (var raw in settings.Directories)
        {
            var dir = SvnLogParser.NormalizeDir(raw, settings.SvnUrl);
            progress?.Report($"Consultando {dir}");
            try
            {
                var key = SvnLogParser.RevisionKey(settings.SvnUrl, dir);
                var floor = today.AddDays(-CatchUpDays);
                string xml;
                DateOnly from;
                if (settings.LastRevisions.TryGetValue(key, out var lastRev))
                {
                    xml = await svn.LogFromRevisionAsync(settings.SvnUrl, dir, lastRev, ct);
                    from = floor; // o que for mais antigo que a janela nao gera build mesmo
                }
                else
                {
                    xml = await svn.LogAsync(settings.SvnUrl, dir, since, ct);
                    from = since;
                }
                var maxRev = SvnLogParser.MaxRevision(xml);
                var repoPath = await ResolveRepoPathAsync(svn, settings.SvnUrl, dir, ct);
                var skipped = new List<string>();
                var found = SvnLogParser.Parse(xml, repoPath, from, today, settings.IgnoredUsers, skipped);
                if (found.Count == 0 && skipped.Count > 0)
                    AppLog.Warn($"SVN ({dir}): {skipped.Count} caminho(s) de commits recentes ignorado(s), nenhuma versao reconhecida. " +
                                "Exemplos: " + string.Join(" | ", skipped.Distinct().Take(5)));
                foreach (var c in found)
                {
                    if (_entries.Any(e => e.Revision == c.Revision && e.Version == c.Version)) continue;
                    AppLog.Info($"Novo commit: r{c.Revision} {c.Author} {c.Version} ({c.Timestamp:dd/MM HH:mm}).");
                    _entries.Add(new LogEntry
                    {
                        Revision = c.Revision, Author = c.Author, Version = c.Version,
                        Timestamp = c.Timestamp, Status = BuildStatus.Pending
                    });
                }
                // a revisao so e guardada depois que os commits viraram linhas: se algo falhar acima, ela nao avanca
                if (maxRev is { } rev && rev > lastRev) settings.LastRevisions[key] = rev;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                allOk = false;
                AppLog.Warn($"SVN ({dir}) falhou.", ex);
                messages.Add($"SVN ({dir}): {ex.Message}");
            }
        }

        // so avanca a marca se todos os diretorios foram lidos; senao a proxima varredura repete o(s) dia(s)
        if (allOk) settings.LastScan = startedAt;

        MarkSuperseded(_entries, today);
        // ate aqui so leu o SVN e pode ser cancelado. Disparar builds nao: parar no meio de um disparo (depois do
        // pedido ao Jenkins e antes de gravar o estado) faria o mesmo commit disparar de novo.
        ct.ThrowIfCancellationRequested();
        messages.AddRange(await TriggerPendingAsync(settings, progress, CancellationToken.None));
        return messages;
    }

    private readonly Dictionary<string, string> _repoPaths = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Caminho do diretorio dentro do repositorio (guardado: nao muda entre varreduras). Se o svn info falhar, usa o
    /// que o operador digitou e registra o motivo, sem derrubar a varredura.
    /// </summary>
    private async Task<string> ResolveRepoPathAsync(SvnClient svn, string baseUrl, string dir, CancellationToken ct)
    {
        var key = baseUrl.Trim().TrimEnd('/') + dir;
        if (_repoPaths.TryGetValue(key, out var cached)) return cached;
        try
        {
            var path = await svn.RepoPathAsync(baseUrl, dir, ct);
            _repoPaths[key] = path;
            if (!string.Equals(path, dir, StringComparison.OrdinalIgnoreCase))
                AppLog.Info($"Diretorio {dir}: caminho dentro do repositorio e {path}.");
            return path;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            AppLog.Warn($"Nao foi possivel descobrir o caminho de {dir} no repositorio; usando o informado.", ex);
            return dir;
        }
    }

    /// <summary>
    /// Se a mesma versao teve varios commits recentes, so o mais novo gera build: os mais antigos que ainda
    /// estao Pendentes viram "Ignorado". Linhas ja disparadas mantem o status real (Gerado/Erro/Em andamento).
    /// </summary>
    public static void MarkSuperseded(IEnumerable<LogEntry> entries, DateOnly today)
    {
        foreach (var group in entries.Where(e => IsRecent(e, today)).GroupBy(e => e.Version))
        {
            var ordered = group.OrderByDescending(e => e.Timestamp).ThenByDescending(e => e.RevisionNumber).ToList();
            foreach (var older in ordered.Skip(1).Where(e => e.Status == BuildStatus.Pending))
            {
                older.Status = BuildStatus.Ignored;
                AppLog.Info($"r{older.Revision} ({older.Version}) ignorado: existe commit mais novo da mesma versao.");
            }
        }
    }

    /// <summary>
    /// Builds da mesma versao ainda "Em andamento" (fora a propria linha). Um disparo novo aborta todos eles: os
    /// dois usariam a mesma pasta, e o concluido.txt/erro.txt do antigo seria atribuido ao novo.
    /// </summary>
    public static List<LogEntry> RunningBuilds(IEnumerable<LogEntry> entries, LogEntry entry) =>
        entries.Where(e => !ReferenceEquals(e, entry) && e.Version == entry.Version && e.Status == BuildStatus.InProgress).ToList();

    private DateTime _nextPendingTry = DateTime.MinValue;
    private int _pendingFailures;

    /// <summary>
    /// Ha pendentes recentes e ja passou a espera depois da ultima falha de disparo (2, 4, 8, 16, 30 min)? Assim os
    /// pendentes de um Jenkins que voltou nao esperam a proxima varredura.
    /// </summary>
    public bool CanRetryPending(DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        return now >= _nextPendingTry &&
               _entries.Any(e => e.Status == BuildStatus.Pending && !e.Dismissed && IsRecent(e, today));
    }

    /// <summary>Dispara os pendentes recentes. Se a versao ja tem build em andamento, ele e abortado e o mais novo comeca.</summary>
    public async Task<List<string>> TriggerPendingAsync(AppSettings settings, IProgress<string>? progress, CancellationToken ct)
    {
        var messages = new List<string>();
        var today = DateOnly.FromDateTime(DateTime.Now);
        var pending = _entries.Where(e => e.Status == BuildStatus.Pending && !e.Dismissed && IsRecent(e, today))
            .OrderBy(e => e.Timestamp).ToList();
        if (pending.Count == 0) return messages;
        try { return await TriggerAllAsync(pending, settings, progress, messages, ct); }
        finally
        {
            // falhou: espera um pouco mais a cada vez; deu certo (sem mensagens): volta a tentar sem espera
            if (messages.Count > 0) _nextPendingTry = DateTime.Now + AlertOutbox.Backoff(++_pendingFailures);
            else { _pendingFailures = 0; _nextPendingTry = DateTime.MinValue; }
        }
    }

    private async Task<List<string>> TriggerAllAsync(List<LogEntry> pending, AppSettings settings,
        IProgress<string>? progress, List<string> messages, CancellationToken ct)
    {
        using var jenkins = CreateJenkins(settings, messages);
        if (jenkins is null) return messages;

        for (var i = 0; i < pending.Count; i++)
        {
            progress?.Report($"Disparando {pending[i].Version}");
            if (!await TriggerAsync(pending[i], settings, jenkins, messages, ct))
            {
                // Jenkins fora do ar: cada disparo esperaria o timeout. Os demais ficam Pendentes para a proxima verificacao.
                var left = pending.Count - i - 1;
                if (left > 0)
                {
                    messages.Add($"Jenkins inacessivel: {left} disparo(s) adiado(s) para a proxima verificacao.");
                    AppLog.Warn($"Jenkins inacessivel: {left} disparo(s) adiado(s).");
                }
                break;
            }
        }
        return messages;
    }

    /// <summary>Reprocessa uma linha (menu "Reprocessar").</summary>
    public async Task<List<string>> ReprocessAsync(LogEntry entry, AppSettings settings, CancellationToken ct)
    {
        var messages = new List<string>();
        using var jenkins = CreateJenkins(settings, messages);
        if (jenkins is null) return messages;
        _ = await TriggerAsync(entry, settings, jenkins, messages, ct);
        return messages;
    }

    private JenkinsClient? CreateJenkins(AppSettings settings, List<string> messages)
    {
        try
        {
            if (_jenkinsFactory is not null) return _jenkinsFactory(settings);
            return new JenkinsClient(settings.JenkinsUrl, settings.JenkinsUser, settings.Password);
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException)
        {
            AppLog.Warn($"URL do Jenkins invalida: '{settings.JenkinsUrl}'.", ex);
            messages.Add($"URL do Jenkins invalida: {ex.Message}");
            return null;
        }
    }

    /// <summary>false quando o Jenkins nao foi alcancado (sem conexao ou timeout): nao adianta tentar os proximos.</summary>
    private async Task<bool> TriggerAsync(LogEntry entry, AppSettings settings, JenkinsClient jenkins,
        List<string> messages, CancellationToken ct)
    {
        try
        {
            await JobPreparer.EnsureAsync(entry.Version, settings, jenkins, ct);

            // build antigo da mesma versao ainda rodando (ou na fila): aborta e segue com o novo
            var running = RunningBuilds(_entries, entry);
            if (running.Count > 0)
            {
                await jenkins.AbortBuildAsync(entry.Version, ct);
                foreach (var old in running)
                {
                    old.ErrorDetail = $"Abortado: substituído pelo commit r{entry.Revision}.";
                    old.FinishedAt = DateTime.Now;
                    old.Suspect = "";
                    old.Status = BuildStatus.Ignored;
                    AppLog.Info($"Build da r{old.Revision} ({old.Version}) abortado: substituido pela r{entry.Revision}.");
                }
            }

            await ClearResultFilesAsync(settings, entry, ct);
            var queueItem = await jenkins.TriggerBuildAsync(settings.BuildUrlTemplate, entry.Version, ct);
            entry.QueueItemId = queueItem;
            entry.BuildNumber = null;
            _finishedSeen.Remove(entry);

            entry.ErrorDetail = null;
            entry.StartedAt = DateTime.Now;
            entry.AlertedError = entry.AlertedSlow = entry.AlertedDone = false;   // novo disparo: novos avisos valem
            entry.AutoClosed = false;                                              // e o fechamento automatico volta a valer
            entry.Suspect = null;
            entry.FinishedAt = null;   // reprocessado: o término anterior deixa de valer
            entry.Status = BuildStatus.InProgress;
            BuildTriggered?.Invoke(entry);
            AppLog.Info($"Build disparado: r{entry.Revision} ({entry.Version})" +
                        (queueItem is { } q ? $", item {q} na fila." : "."));
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Mantem o status: sera tentado de novo na proxima verificacao.
            // Inclui o timeout do HttpClient, que chega como TaskCanceledException.
            var detail = ex is TaskCanceledException ? "tempo esgotado aguardando resposta do Jenkins." : ex.Message;
            AppLog.Warn($"Jenkins ({entry.Version}) falhou ao disparar r{entry.Revision}.", ex);
            messages.Add($"Jenkins ({entry.Version}): {detail}");
            return !Unreachable(ex);
        }
    }

    /// <summary>Falha de conexao ou timeout (nao e resposta de erro do Jenkins, que traz um codigo HTTP).</summary>
    private static bool Unreachable(Exception ex) =>
        ex is TaskCanceledException || ex is System.Net.Http.HttpRequestException { StatusCode: null };

    /// <summary>
    /// Apaga concluido.txt/erro.txt que tenham sobrado de um build anterior, para nao serem atribuidos ao novo.
    /// Arquivo em uso (ex.: o build abortado ainda o segura) e tentado de novo por alguns segundos. Se continuar
    /// preso, o disparo segue mesmo assim e o arquivo velho e ignorado ate ser reescrito (ver StaleErrorStamp).
    /// </summary>
    public static async Task ClearResultFilesAsync(AppSettings settings, LogEntry entry, CancellationToken ct,
        TimeSpan? retryDelay = null)
    {
        entry.StaleDoneStamp = entry.StaleErrorStamp = null;
        foreach (var (folder, name) in ResultFolders(settings, entry.Version)
                     .SelectMany(f => new[] { DoneFile, ErrorFile }.Select(n => (f, n))))
        {
            var path = Path.Combine(folder, name);
            if (!File.Exists(path)) continue;

            var deleted = false;
            for (var attempt = 1; attempt <= ClearAttempts && !deleted; attempt++)
            {
                try
                {
                    File.Delete(path);
                    deleted = true;
                    AppLog.Info($"Resultado antigo removido antes do disparo: {path}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt == ClearAttempts)
                        AppLog.Warn($"{path} continua em uso.", ex);
                    else
                        await Task.Delay(retryDelay ?? TimeSpan.FromSeconds(1), ct);
                }
            }
            if (deleted) continue;

            var stamp = WriteStamp(path);
            if (name == ErrorFile) entry.StaleErrorStamp = stamp; else entry.StaleDoneStamp = stamp;
            AppLog.Warn($"Disparo segue com {path} ainda na pasta (em uso); ele sera ignorado ate o proximo build reescreve-lo.");
        }
    }

    private const int ClearAttempts = 5;

    /// <summary>Sufixo de pasta de geracao usado por alguns jobs (ex.: 379.48.02.40_MENIL_DESENV).</summary>
    public const string DevSuffix = "_DESENV";

    /// <summary>Pastas onde o Jenkins pode gravar concluido.txt/erro.txt: a da versao e a variante _DESENV.</summary>
    public static IEnumerable<string> ResultFolders(AppSettings settings, string version)
    {
        yield return Path.Combine(settings.GenerationRoot, version);
        yield return Path.Combine(settings.GenerationRoot, version + DevSuffix);
    }

    private static DateTime? WriteStamp(string path)
    {
        try { return File.GetLastWriteTimeUtc(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>O arquivo existe e nao e o resto velho que o app ja sabe que pertence a um build anterior.</summary>
    private static bool IsResult(string path, DateTime? staleStamp) =>
        File.Exists(path) && !(staleStamp is { } stale && WriteStamp(path) == stale);

    /// <summary>Procura concluido.txt / erro.txt na pasta de geracao das versoes em andamento.</summary>
    /// <returns>true se alguma linha terminou (Gerado ou Erro).</returns>
    public bool RefreshStatus(AppSettings settings)
    {
        var finished = false;
        foreach (var entry in _entries.Where(e => e.Status == BuildStatus.InProgress).ToList())
        {
            var folders = ResultFolders(settings, entry.Version).ToList();
            var done = folders.Select(f => Path.Combine(f, DoneFile)).FirstOrDefault(f => IsResult(f, entry.StaleDoneStamp)) ?? "";
            var error = folders.Select(f => Path.Combine(f, ErrorFile)).FirstOrDefault(f => IsResult(f, entry.StaleErrorStamp)) ?? "";

            if (done.Length > 0)
            {
                entry.FinishedAt = DateTime.Now;
                entry.Status = BuildStatus.Generated;
                finished = true;
                AppLog.Info($"Versao gerada: {entry.Version} (r{entry.Revision}).");
                TryDelete(done);
                VarreduraNotifier.Notify(settings, entry);
            }
            else if (error.Length > 0)
            {
                entry.ErrorDetail = ReadErrorSnippet(error);
                entry.FinishedAt = DateTime.Now;
                entry.Status = BuildStatus.Error;
                finished = true;
                AppLog.Warn($"Versao com erro: {entry.Version} (r{entry.Revision}). {entry.ErrorDetail?.ReplaceLineEndings(" ")}");
                // consumido: um erro.txt deixado na pasta marcaria como Erro o proximo build desta versao
                TryDelete(error);
                VarreduraNotifier.Notify(settings, entry);
            }
        }
        return finished;
    }

    // ------------------------------------------------------------------ resultado segundo o Jenkins

    /// <summary>Linhas cujo build o Jenkins ja deu por terminado e que seguem sem arquivo de resultado.</summary>
    private readonly HashSet<LogEntry> _finishedSeen = new();
    private int _polling;

    /// <summary>
    /// Segunda fonte para as linhas "Em andamento": pergunta ao Jenkins se o build ainda existe. Cobre o que os
    /// arquivos nao mostram (build abortado, falha antes de escrever erro.txt, job parado na fila).
    /// Roda depois de RefreshStatus: o arquivo de resultado sempre tem prioridade.
    /// </summary>
    /// <returns>true se alguma linha terminou (Erro) por causa disso.</returns>
    public async Task<bool> RefreshJenkinsAsync(AppSettings settings, CancellationToken ct)
    {
        var watching = _entries.Where(e => e.Status == BuildStatus.InProgress && (e.QueueItemId != null || e.BuildNumber != null)).ToList();
        if (watching.Count == 0 || Interlocked.Exchange(ref _polling, 1) == 1) return false;
        try
        {
            using var jenkins = CreateJenkins(settings, new List<string>());
            if (jenkins is null) return false;

            var finished = false;
            foreach (var entry in watching)
            {
                try
                {
                    var state = await jenkins.GetBuildStateAsync(entry.Version, entry.QueueItemId, entry.BuildNumber, ct);
                    string? reason = null;
                    if (WillFailFromJenkins(entry, state) && state.Number is { } number)
                    {
                        // vai virar Erro sem erro.txt: busca o fim do console para dizer o motivo (se nao der, segue sem ele)
                        try { reason = JenkinsClient.ErrorFromConsole(await jenkins.GetConsoleTailAsync(entry.Version, number, ct)); }
                        catch (Exception ex) when (!ct.IsCancellationRequested && ex is System.Net.Http.HttpRequestException or TaskCanceledException)
                        { AppLog.Warn($"Jenkins ({entry.Version}): nao foi possivel ler o console do build #{number}.", ex); }
                    }
                    if (ApplyJenkinsState(entry, state, settings, reason)) finished = true;
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    AppLog.Warn($"Jenkins ({entry.Version}): nao foi possivel consultar o build.", ex);
                    if (Unreachable(ex)) break;
                }
            }
            return finished;
        }
        finally { Volatile.Write(ref _polling, 0); }
    }

    /// <summary>
    /// Aplica o estado informado pelo Jenkins a uma linha "Em andamento". So marca Erro quando o build terminou mal
    /// e continua sem arquivo de resultado numa segunda consulta seguida (da tempo de o arquivo aparecer).
    /// </summary>
    /// <returns>true se a linha virou Erro.</returns>
    public bool ApplyJenkinsState(LogEntry entry, JenkinsBuildState state, AppSettings settings, string? consoleReason = null)
    {
        if (entry.Status != BuildStatus.InProgress) return false;
        if (state.Number is { } n) entry.BuildNumber = n;

        const string queuedPrefix = "Na fila do Jenkins";
        if (state.Phase != JenkinsPhase.Queued && entry.ErrorDetail?.StartsWith(queuedPrefix, StringComparison.Ordinal) == true)
            entry.ErrorDetail = null;

        switch (state.Phase)
        {
            case JenkinsPhase.Queued:
                entry.ErrorDetail = string.IsNullOrWhiteSpace(state.Why) ? queuedPrefix + "." : $"{queuedPrefix}: {state.Why}";
                _finishedSeen.Remove(entry);
                return false;

            case JenkinsPhase.Cancelled:
                return FailFromJenkins(entry, "Build cancelado na fila do Jenkins (sem erro.txt).", settings);

            case JenkinsPhase.Finished:
                if (_finishedSeen.Add(entry)) return false;   // primeira vez: espera mais uma consulta pelo arquivo
                return FinishedWithoutFile(entry, state, settings, consoleReason);

            default:
                _finishedSeen.Remove(entry);
                return false;
        }
    }

    /// <summary>A proxima consulta vai marcar esta linha como Erro (build ruim, ja visto uma vez, sem arquivo de resultado).</summary>
    private bool WillFailFromJenkins(LogEntry entry, JenkinsBuildState state) =>
        entry.Status == BuildStatus.InProgress && state.Phase == JenkinsPhase.Finished &&
        !string.Equals(state.Result, "SUCCESS", StringComparison.OrdinalIgnoreCase) && _finishedSeen.Contains(entry);

    private bool FinishedWithoutFile(LogEntry entry, JenkinsBuildState state, AppSettings settings, string? consoleReason)
    {
        if (string.Equals(state.Result, "SUCCESS", StringComparison.OrdinalIgnoreCase))
        {
            // nao vira Erro: o concluido.txt pode vir de outra etapa. So deixa o motivo visivel.
            entry.ErrorDetail = $"Jenkins: build #{state.Number} terminou com sucesso, mas o {DoneFile} nao apareceu.";
            return false;
        }
        var detail = $"Jenkins: build #{state.Number} terminou como {state.Result} (sem {ErrorFile}).";
        if (!string.IsNullOrWhiteSpace(consoleReason)) detail += " " + consoleReason;
        return FailFromJenkins(entry, detail, settings);
    }

    private bool FailFromJenkins(LogEntry entry, string detail, AppSettings settings)
    {
        entry.ErrorDetail = detail;
        entry.FinishedAt = DateTime.Now;
        entry.Status = BuildStatus.Error;
        _finishedSeen.Remove(entry);
        AppLog.Warn($"Versao com erro: {entry.Version} (r{entry.Revision}). {detail}");
        VarreduraNotifier.Notify(settings, entry, VarreduraNotifier.FromJenkins);
        return true;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // ClearResultFilesAsync tenta de novo antes do proximo disparo desta versao
            AppLog.Warn($"Nao foi possivel apagar {path}.", ex);
        }
    }

    /// <summary>
    /// Para linhas com erro ainda sem pesquisa: procura, nos commits da mesma versao no mesmo dia (do mais novo
    /// ao mais antigo), o primeiro que alterou o arquivo citado no erro.
    /// </summary>
    public async Task ResolveSuspectsAsync(AppSettings settings, CancellationToken ct)
    {
        var svn = new SvnClient(settings.SvnExecutable);
        foreach (var entry in _entries.Where(e => e.Status == BuildStatus.Error && e.Suspect is null).ToList())
        {
            try
            {
                var file = ErrorBlame.ExtractFile(entry.ErrorDetail);
                if (file is null) { entry.Suspect = ""; continue; }

                var candidates = _entries
                    .Where(e => e.Version == entry.Version && e.Timestamp.Date == entry.Timestamp.Date && !e.Dismissed)
                    .OrderByDescending(e => e.RevisionNumber)
                    .ToList();
                foreach (var c in candidates)
                {
                    var xml = await svn.RevisionPathsAsync(settings.SvnUrl, c.Revision, ct);
                    if (!ErrorBlame.Touches(xml, file)) continue;
                    entry.Suspect = $"{c.Author} (Rev {c.Revision}, {file})";
                    AppLog.Info($"Erro r{entry.Revision}: {file} alterado por {c.Author} na r{c.Revision}.");
                    break;
                }
                entry.Suspect ??= "";
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // sem resposta do SVN: deixa nulo para tentar de novo na proxima verificacao
                AppLog.Warn($"Nao foi possivel descobrir o responsavel pelo erro de r{entry.Revision}.", ex);
            }
        }
    }

    private static string ReadErrorSnippet(string path)
    {
        try
        {
            var text = File.ReadAllText(path);
            var idx = text.IndexOf("Fatal", StringComparison.Ordinal);
            if (idx >= 0) text = text[idx..];
            return text.Length > 200 ? text[..200] : text;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }
}
