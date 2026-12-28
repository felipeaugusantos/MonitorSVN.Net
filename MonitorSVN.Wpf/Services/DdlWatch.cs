using DdlCore = global::DdlMonitor;
using Microsoft.Extensions.Logging.Abstractions;
using MonitorSVN.Models;

namespace MonitorSVN.Services;

/// <summary>Resultado de uma conferencia. <see cref="Subject"/> nulo = nada de novo para avisar.</summary>
public sealed record DdlWatchOutcome(string? Subject, string Text, string? ReportPath, IReadOnlyList<string> Problems);

/// <summary>
/// Liga o DdlMonitor ao Monitor SVN: usa as pastas do SVN, o MySQL e o Diario ja configurados e, a cada varredura, avisa
/// em quais bancos modelo o script DDL de um req ainda precisa ser aplicado. So le (svn log e SELECT).
/// </summary>
public static class DdlWatch
{
    /// <summary>Pasta de trabalho (scripts, estado, relatorios) dentro da pasta de dados do Monitor SVN.</summary>
    public static string WorkFolder(string dataFolder) => Path.Combine(dataFolder, "DdlMonitor");

    public static bool IsReady(AppSettings s) =>
        s.DdlWatchEnabled && s.Directories.Count > 0 &&
        !string.IsNullOrWhiteSpace(s.MySqlHost) && !string.IsNullOrWhiteSpace(s.MySqlUser) &&
        !string.IsNullOrWhiteSpace(s.SvnUrl);

    /// <summary>URL completa de cada diretorio monitorado (SvnUrl + caminho), sem barra no fim.</summary>
    public static List<string> FolderUrls(AppSettings s) =>
        s.Directories.Select(d => s.SvnUrl.Trim().TrimEnd('/') + SvnLogParser.NormalizeDir(d, s.SvnUrl).TrimEnd('/')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static DdlCore.Configuration.DdlMonitorOptions BuildOptions(AppSettings s, string dataFolder)
    {
        var work = WorkFolder(dataFolder);
        var o = new DdlCore.Configuration.DdlMonitorOptions
        {
            ScriptsFolder = Path.Combine(work, "scripts"),
            ReportsFolder = Path.Combine(work, "reports"),
            StatePath = Path.Combine(work, "state.json"),
            DefaultLookbackDays = MonitorService.CatchUpDays,
        };
        o.Svn.Executable = string.IsNullOrWhiteSpace(s.SvnExecutable) ? "svn" : s.SvnExecutable;
        o.Svn.Folders = FolderUrls(s);
        o.Mysql.Host = s.MySqlHost.Trim();
        o.Mysql.Port = s.MySqlPort;
        o.Mysql.User = s.MySqlUser.Trim();
        o.Mysql.Password = s.MySqlPassword;
        o.Diario.Enabled = !string.IsNullOrWhiteSpace(s.DiarioHost) && !string.IsNullOrWhiteSpace(s.DiarioUser);
        o.Diario.Host = s.DiarioHost.Trim();
        o.Diario.Port = s.DiarioPort;
        o.Diario.Database = s.DiarioDatabase.Trim();
        o.Diario.User = s.DiarioUser.Trim();
        o.Diario.Password = s.DiarioPassword;
        return o;
    }

    private static (DateTime At, string Key, List<string> Databases)? _dbCache;

    /// <summary>Lista de bancos do MySQL com cache de 5 min (Explicar e Gerar script pedem varias vezes seguidas; a lista quase nao muda).</summary>
    private static async Task<List<string>> ListDatabasesCachedAsync(DdlCore.Configuration.MySqlOptions m, CancellationToken ct)
    {
        var key = $"{m.Host}:{m.Port}:{m.User}";
        if (_dbCache is { } c && c.Key == key && DateTime.Now - c.At < TimeSpan.FromMinutes(5)) return c.Databases;
        var list = await MySqlSchema.ListDatabasesAsync(m.Host, m.Port, m.User, m.Password, ct);
        _dbCache = (DateTime.Now, key, list);
        return list;
    }

    /// <summary>Uma operacao por vez sobre o state.json (varredura, ignorar, explicar): evita regravar o estado por cima.</summary>
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static string StatePath(string dataFolder) => Path.Combine(WorkFolder(dataFolder), "state.json");

    public static async Task<DdlWatchOutcome> RunAsync(AppSettings s, string dataFolder, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try { return await RunCoreAsync(s, dataFolder, ct); }
        finally { Gate.Release(); }
    }

    /// <summary>Conta, sem gravar nada, o que o monitor faz com o req (commits, DDL, banco, pendencias).</summary>
    public static async Task<string> ExplainAsync(AppSettings s, string dataFolder, int req, CancellationToken ct) =>
        (await ExplainWithSummaryAsync(s, dataFolder, req, ct)).Text;

    /// <summary>Como <see cref="ExplainAsync"/>, mais o resumo estruturado (nulo quando a analise nem chegou a rodar, ex.: MySQL fora do ar).</summary>
    public static async Task<(string Text, DdlCore.Analysis.ReqSummary? Summary)> ExplainWithSummaryAsync(AppSettings s, string dataFolder, int req, CancellationToken ct)
    {
        var o = BuildOptions(s, dataFolder);
        DdlCore.Scripts.ScriptFolderInitializer.EnsureFolder(o.ScriptsFolder);
        List<string> available;
        try { available = await ListDatabasesCachedAsync(o.Mysql, ct); }
        catch (MySqlConnector.MySqlException ex) { return ($"Não foi possível listar os bancos do MySQL {o.Mysql.Host}:{o.Mysql.Port}: {ex.Message}", null); }

        var folderSource = new DdlCore.Scripts.FolderDdlSource(o.ScriptsFolder);
        DdlCore.Scripts.IDdlSource source = o.Diario.Enabled
            ? new DdlCore.Scripts.CompositeDdlSource(folderSource, new DdlCore.Scripts.DiarioDdlSource(o.Diario))
            : folderSource;
        var explainer = new DdlCore.Analysis.ReqExplainer(o, new DdlCore.Svn.CachingSvnClient(new DdlCore.Svn.SvnCliClient(o.Svn, new DdlCore.Svn.ProcessRunner())), source,
            new DdlCore.Database.MySqlSchemaInspector(o.Mysql),
            new DdlCore.Database.ConventionDatabaseResolver(new DdlCore.Database.VersionDatabaseMapper([]), available),
            new DdlCore.State.JsonStateStore(o.StatePath));
        await Gate.WaitAsync(ct);   // so le o estado; espera uma varredura em andamento terminar de gravar
        try { return await explainer.ExplainWithSummaryAsync(req, ct); }
        catch (Exception ex) when (ex is DdlCore.Svn.SvnException or DdlCore.State.StateException or InvalidOperationException)
        { return ("Erro: " + ex.Message, null); }
        finally { Gate.Release(); }
    }

    public static async Task<List<DdlCore.State.IgnoreRule>> ListIgnoredAsync(string dataFolder, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try { return new DdlCore.State.JsonStateStore(StatePath(dataFolder)).Load().Ignored.OrderBy(r => r.Req).ToList(); }
        finally { Gate.Release(); }
    }

    /// <summary>
    /// Passa a ignorar o req (em todas as pastas se <paramref name="folder"/> for vazio). Devolve os itens que saíram do acompanhamento,
    /// para <see cref="UnignoreAsync"/> poder desfazer por completo.
    /// </summary>
    public static async Task<List<DdlCore.State.WatchItem>> IgnoreAsync(string dataFolder, int req, string? folder, string note, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var store = new DdlCore.State.JsonStateStore(StatePath(dataFolder));
            var st = store.Load();
            var before = st.Watch.ToList();
            st.Ignore(req, folder, note, DateTimeOffset.Now);
            var removed = before.Where(w => !st.Watch.Contains(w)).ToList();
            store.Save(st);
            return removed;
        }
        finally { Gate.Release(); }
    }

    /// <summary>Remove a regra de ignorar. Com <paramref name="restore"/> (itens devolvidos pelo Ignorar), o req volta ao acompanhamento do jeito que estava.</summary>
    public static async Task<int> UnignoreAsync(string dataFolder, int req, string? folder, CancellationToken ct,
        IEnumerable<DdlCore.State.WatchItem>? restore = null)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var store = new DdlCore.State.JsonStateStore(StatePath(dataFolder));
            var st = store.Load();
            var n = st.Unignore(req, folder);
            if (restore is not null)
                foreach (var w in restore)
                    if (!st.Watch.Any(x => x.Req == w.Req && string.Equals(x.Folder, w.Folder, StringComparison.OrdinalIgnoreCase)) && !st.IsIgnored(w.Req, w.Folder))
                        st.Watch.Add(w);
            store.Save(st);
            return n;
        }
        finally { Gate.Release(); }
    }

    /// <summary>Req com script pendente (acompanhamento) e os que ja passaram a aplicados (historico), lidos do estado do monitor.</summary>
    public sealed record Tracking(List<DdlCore.State.WatchItem> Pending, List<DdlCore.State.AppliedItem> Applied);

    public static async Task<Tracking> TrackingAsync(string dataFolder, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var st = new DdlCore.State.JsonStateStore(StatePath(dataFolder)).Load();
            return new Tracking(
                st.Watch.Where(w => w.HasPending && !st.IsIgnored(w.Req, w.Folder)).OrderBy(w => w.Date).ToList(),
                st.Applied.OrderByDescending(a => a.AppliedAt).ToList());
        }
        finally { Gate.Release(); }
    }

    /// <summary>Texto do acompanhamento: o que ainda falta rodar e o que ja foi aplicado nos ultimos dias.</summary>
    public static string FormatTracking(Tracking t)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"== AINDA NAO APLICADOS ({t.Pending.Count}) ==");
        if (t.Pending.Count == 0) sb.AppendLine("Nenhum script pendente em acompanhamento.");
        foreach (var w in t.Pending)
            sb.AppendLine($"Req {w.Req} | {DdlCore.Database.VersionDatabaseMapper.LastSegment(w.Folder)} | {w.PendingDatabase} | " +
                          $"{string.Join(", ", w.PendingObjects)} | r{w.Revision} {w.Author} {w.Date.LocalDateTime:dd/MM HH:mm}");
        sb.AppendLine().AppendLine($"== JA APLICADOS (ultimos 90 dias: {t.Applied.Count}) ==");
        if (t.Applied.Count == 0) sb.AppendLine("Nenhum ainda: aparece aqui quando o monitor percebe que o script pendente foi aplicado.");
        foreach (var a in t.Applied)
            sb.AppendLine($"Req {a.Req} | {DdlCore.Database.VersionDatabaseMapper.LastSegment(a.Folder)} | {a.Database} | " +
                          $"{string.Join(", ", a.Objects)} | aplicado em {a.AppliedAt.LocalDateTime:dd/MM HH:mm}");
        return sb.ToString();
    }

    private static async Task<(DdlCore.Analysis.ReqExplainer? Explainer, DdlCore.Configuration.DdlMonitorOptions Options, string? Error)>
        CreateExplainerAsync(AppSettings s, string dataFolder, CancellationToken ct)
    {
        var o = BuildOptions(s, dataFolder);
        DdlCore.Scripts.ScriptFolderInitializer.EnsureFolder(o.ScriptsFolder);
        List<string> available;
        try { available = await ListDatabasesCachedAsync(o.Mysql, ct); }
        catch (MySqlConnector.MySqlException ex) { return (null, o, $"Não foi possível listar os bancos do MySQL {o.Mysql.Host}:{o.Mysql.Port}: {ex.Message}"); }

        var folderSource = new DdlCore.Scripts.FolderDdlSource(o.ScriptsFolder);
        DdlCore.Scripts.IDdlSource source = o.Diario.Enabled
            ? new DdlCore.Scripts.CompositeDdlSource(folderSource, new DdlCore.Scripts.DiarioDdlSource(o.Diario))
            : folderSource;
        return (new DdlCore.Analysis.ReqExplainer(o, new DdlCore.Svn.CachingSvnClient(new DdlCore.Svn.SvnCliClient(o.Svn, new DdlCore.Svn.ProcessRunner())), source,
            new DdlCore.Database.MySqlSchemaInspector(o.Mysql),
            new DdlCore.Database.ConventionDatabaseResolver(new DdlCore.Database.VersionDatabaseMapper([]), available),
            new DdlCore.State.JsonStateStore(o.StatePath)), o, null);
    }

    /// <summary>
    /// Confere o req na hora (so leitura) e grava o .sql dos comandos pendentes por banco em reports/manual. Devolve a mensagem para a
    /// tela e a pasta criada (nula se nao ha nada pendente). Nunca executa o script.
    /// </summary>
    public static Task<(string Message, string? Folder)> GenerateScriptAsync(AppSettings s, string dataFolder, int req, CancellationToken ct) =>
        GenerateCoreAsync(s, dataFolder, [req], false, ct);

    /// <summary>Gera de uma vez o script de todos os reqs que o monitor tem como nao aplicados (um .sql por banco, reqs na ordem do commit).</summary>
    public static async Task<(string Message, string? Folder)> GenerateAllPendingAsync(AppSettings s, string dataFolder, CancellationToken ct)
    {
        var t = await TrackingAsync(dataFolder, ct);
        var reqs = t.Pending.Select(w => w.Req).Distinct().OrderBy(r => r).ToList();
        if (reqs.Count == 0) return ("Nenhum script pendente em acompanhamento. Nada a gerar.", null);
        return await GenerateCoreAsync(s, dataFolder, reqs, true, ct);
    }

    private static async Task<(string Message, string? Folder)> GenerateCoreAsync(AppSettings s, string dataFolder, IReadOnlyList<int> reqs, bool all, CancellationToken ct)
    {
        var (explainer, o, error) = await CreateExplainerAsync(s, dataFolder, ct);
        if (explainer is null) return (error!, null);
        await Gate.WaitAsync(ct);
        try
        {
            var now = DateTimeOffset.Now;
            var merged = new DdlCore.Analysis.RunResult { At = now };
            var sb = new System.Text.StringBuilder();
            // varios reqs ao mesmo tempo (ate 3); o resultado volta na ordem do commit. Para "todos os pendentes" nao ha busca no SVN:
            // as pastas vem do acompanhamento do monitor, que e justamente a lista de nao aplicados.
            var results = new (DdlCore.Analysis.RunResult Result, List<string> Notes)[reqs.Count];
            using (var gate = new SemaphoreSlim(3))
                await Task.WhenAll(reqs.Select(async (req, i) =>
                {
                    await gate.WaitAsync(ct);
                    try { results[i] = await explainer.GenerateAsync(req, now, ct, fromStateOnly: all); }
                    finally { gate.Release(); }
                }));
            for (var i = 0; i < reqs.Count; i++)
            {
                merged.Rows.AddRange(results[i].Result.Rows);
                foreach (var n in results[i].Notes) sb.AppendLine(reqs.Count > 1 ? $"Req {reqs[i]}: {n}" : n);
            }
            var pendingReqs = merged.Rows.Where(r => r.Result.Status == DdlCore.Analysis.ObjectStatus.Pending).Select(r => r.Req).Distinct().OrderBy(r => r).ToList();
            if (pendingReqs.Count == 0)
            {
                sb.Insert(0, (reqs.Count == 1 ? $"Req {reqs[0]}: nenhum objeto pendente." : $"{reqs.Count} req(s) conferido(s): nenhum objeto pendente.") + " Nada a gerar." + Environment.NewLine);
                return (sb.ToString().TrimEnd(), null);
            }
            var pending = merged.Rows.Count(r => r.Result.Status == DdlCore.Analysis.ObjectStatus.Pending);
            var tag = all ? "pendentes" : $"req{reqs[0]}";
            var folder = Path.Combine(o.ReportsFolder, "manual", $"{now:yyyy-MM-dd_HHmm}_{tag}_scripts");
            var files = DdlCore.Reporting.ScriptFileWriter.Write(folder, merged);
            sb.Insert(0, $"{pending} objeto(s) pendente(s) em {pendingReqs.Count} req(s) ({string.Join(", ", pendingReqs)}). Arquivo(s) gerado(s) em:{Environment.NewLine}{folder}{Environment.NewLine}" +
                         string.Join(Environment.NewLine, files.Select(f => "  " + Path.GetFileName(f))) + Environment.NewLine +
                         "Os reqs ficam na ordem do commit. Comandos que o monitor não confere vêm comentados (conferir à mão)." + Environment.NewLine +
                         "Revise e rode no Workbench; o app não executa o arquivo." + Environment.NewLine);
            return (sb.ToString().TrimEnd(), folder);
        }
        catch (Exception ex) when (ex is DdlCore.Svn.SvnException or DdlCore.State.StateException or InvalidOperationException)
        { return ("Erro: " + ex.Message, null); }
        finally { Gate.Release(); }
    }

    private static async Task<DdlWatchOutcome> RunCoreAsync(AppSettings s, string dataFolder, CancellationToken ct)
    {
        var o = BuildOptions(s, dataFolder);
        DdlCore.Scripts.ScriptFolderInitializer.EnsureFolder(o.ScriptsFolder);

        List<string> available;
        try { available = await MySqlSchema.ListDatabasesAsync(o.Mysql.Host, o.Mysql.Port, o.Mysql.User, o.Mysql.Password, ct); }
        catch (MySqlConnector.MySqlException ex)
        {
            return new DdlWatchOutcome(null, "", null, [$"nao foi possivel listar os bancos do MySQL {o.Mysql.Host}:{o.Mysql.Port}: {ex.Message}"]);
        }

        var folderSource = new DdlCore.Scripts.FolderDdlSource(o.ScriptsFolder);
        DdlCore.Scripts.IDdlSource source = o.Diario.Enabled
            ? new DdlCore.Scripts.CompositeDdlSource(folderSource, new DdlCore.Scripts.DiarioDdlSource(o.Diario))
            : folderSource;
        var runner = new DdlCore.Analysis.MonitorRunner(
            o,
            new DdlCore.Svn.SvnCliClient(o.Svn, new DdlCore.Svn.ProcessRunner()),
            source,
            new DdlCore.Database.MySqlSchemaInspector(o.Mysql),
            new DdlCore.Database.ConventionDatabaseResolver(new DdlCore.Database.VersionDatabaseMapper([]), available),
            new DdlCore.State.JsonStateStore(o.StatePath),
            NullLogger<DdlCore.Analysis.MonitorRunner>.Instance);

        DdlCore.Analysis.RunResult result;
        try { result = await runner.RunAsync(false, folderSource.FolderWarnings(), ct); }
        catch (DdlCore.State.StateException ex) { return new DdlWatchOutcome(null, "", null, [ex.Message]); }

        // erros (svn, banco modelo, Diario) viram avisos do monitor; o resto so vira aviso se ha algo novo a dizer
        var problems = result.Errors.ToList();
        if (!result.HasContent || (result.Rows.Count == 0 && result.NoScript.Count == 0))
            return new DdlWatchOutcome(null, "", null, problems);

        var report = DdlCore.Reporting.ReportWriter.Write(o.ReportsFolder, result).Txt;
        var (subject, text) = Summarize(result, report, o.ScriptsFolder);
        return new DdlWatchOutcome(subject, text, report, problems);
    }

    /// <summary>Assunto curto (bandeja, titulo do e-mail) e texto completo do aviso.</summary>
    public static (string? Subject, string Text) Summarize(DdlCore.Analysis.RunResult r, string reportPath, string scriptsFolder)
    {
        var notices = DdlCore.Reporting.ReportFormatter.Notices(r);
        if (notices.Count == 0 && r.NoScript.Count == 0) return (null, "");

        var parts = new List<string>();
        if (notices.Count > 0) parts.Add($"{notices.Count} req(s) com script DDL a aplicar");
        if (r.NoScript.Count > 0) parts.Add($"{r.NoScript.Count} req(s) sem script cadastrado");
        var subject = string.Join("; ", parts);

        var sb = new System.Text.StringBuilder();
        foreach (var n in notices) sb.AppendLine(n);
        if (r.NoScript.Count > 0)
        {
            if (notices.Count > 0) sb.AppendLine();
            sb.AppendLine("Reqs sem script cadastrado (cole o DDL do Diário em " + scriptsFolder + "): " +
                          string.Join(", ", r.NoScript.Select(n => n.Req)));
        }
        if (r.Warnings.Count > 0)
        {
            sb.AppendLine().AppendLine("Avisos:");
            foreach (var w in r.Warnings.Take(5)) sb.AppendLine("- " + w);
            if (r.Warnings.Count > 5) sb.AppendLine($"- ... e mais {r.Warnings.Count - 5} (veja o relatório)");
        }
        sb.AppendLine().AppendLine("Alarme falso ou req que não vale? Consultas → Conferência de DDL → Ignorar.");
        sb.Append("Relatório completo: ").Append(reportPath);
        var scripts = DdlCore.Reporting.ScriptFileWriter.FolderFor(reportPath);
        if (Directory.Exists(scripts)) sb.AppendLine().Append("Scripts pendentes por banco: ").Append(scripts);
        return (subject, sb.ToString());
    }
}
