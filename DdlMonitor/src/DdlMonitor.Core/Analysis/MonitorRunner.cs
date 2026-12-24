using System.Globalization;
using DdlMonitor.Configuration;
using DdlMonitor.Database;
using DdlMonitor.Parsing;
using DdlMonitor.Scripts;
using DdlMonitor.State;
using DdlMonitor.Svn;
using Microsoft.Extensions.Logging;

namespace DdlMonitor.Analysis;

public sealed record ReportRow(int Req, string Version, string Database, ObjectResult Result, long Revision, string Author, DateTimeOffset Date, string? AlterationStatus = null);

public sealed record NoScriptReq(int Req, IReadOnlyList<string> Versions, long Revision, string Author);

public sealed class RunResult
{
    public DateTimeOffset At { get; init; }
    public List<ReportRow> Rows { get; } = [];
    public List<NoScriptReq> NoScript { get; } = [];
    public List<string> Warnings { get; } = [];
    public List<string> Errors { get; } = [];

    public bool HasPending => Rows.Any(r => r.Result.Status == ObjectStatus.Pending);
    public bool HasContent => Rows.Count > 0 || NoScript.Count > 0 || Errors.Count > 0 || Warnings.Count > 0;

    /// <summary>0 sem pendencias novas, 1 ha pendencias, 2 erro de execucao (tem precedencia).</summary>
    public int ExitCode => Errors.Count > 0 ? 2 : HasPending ? 1 : 0;
}

public sealed class MonitorRunner(
    DdlMonitorOptions options,
    ISvnClient svn,
    IDdlSource source,
    ISchemaInspector schemaInspector,
    IDatabaseResolver resolver,
    IStateStore stateStore,
    ILogger<MonitorRunner> log,
    Func<DateTimeOffset>? clock = null)
{
    private const string NoScriptSignature = "SEM-SCRIPT";
    private const string UnmappedSignature = "SEM-BANCO";
    private const string NoDdlSignature = "SEM-DDL";
    private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.Now);

    /// <param name="repeatNotified">Ignora o que ja foi avisado e reavisa tudo o que ainda esta em acompanhamento.</param>
    /// <param name="extraWarnings">Avisos de fora (ex.: nomes de arquivo fora da convencao), mostrados so se houver relatorio.</param>
    public async Task<RunResult> RunAsync(bool repeatNotified, IReadOnlyList<string> extraWarnings, CancellationToken ct)
    {
        var now = _now();
        var result = new RunResult { At = now };
        var state = stateStore.Load();
        var fresh = new HashSet<(int, string)>();

        // 1) commits novos -> itens em acompanhamento
        var since = options.ResolveStartDate(DateOnly.FromDateTime(now.LocalDateTime));
        foreach (var folder in options.Svn.Folders)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                long? last = state.LastRevision.TryGetValue(folder, out var l) ? l : null;
                var commits = await svn.GetCommitsAsync(folder, last, since, ct);
                log.LogInformation("{Folder}: {Count} commit(s) novo(s)", VersionDatabaseMapper.LastSegment(folder), commits.Count);
                foreach (var c in commits.Where(c => c.Req is not null).OrderBy(c => c.Revision))
                {
                    var req = c.Req!.Value;
                    foreach (var versionFolder in SvnVersionFolders.Expand(folder, c))
                    {
                        if (state.IsIgnored(req, versionFolder)) continue;
                        var item = state.Watch.FirstOrDefault(w => w.Req == req && string.Equals(w.Folder, versionFolder, StringComparison.OrdinalIgnoreCase));
                        if (item is null)
                        {
                            item = new WatchItem { Req = req, Folder = versionFolder };
                            state.Watch.Add(item);
                        }
                        if (c.Revision > item.Revision)
                        {
                            item.Revision = c.Revision; item.Author = c.Author; item.Date = c.Date;
                            item.Signature = null; // commit novo do mesmo req: reavalia e reavisa
                        }
                        fresh.Add((req, versionFolder));
                    }
                }
                if (commits.Count > 0) state.LastRevision[folder] = Math.Max(last ?? 0, commits.Max(c => c.Revision));
            }
            catch (SvnException ex) { result.Errors.Add(ex.Message); }
        }

        state.Watch.RemoveAll(w => state.IsIgnored(w.Req, w.Folder));   // ignorado depois de entrar: sai sem aviso

        // 2) script de cada req em acompanhamento
        var scripts = new Dictionary<int, DdlScriptResult>();
        foreach (var req in state.Watch.Select(w => w.Req).Distinct())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var res = await source.GetAsync(req, ct);
                scripts[req] = res;
            }
            catch (DdlSourceException ex) { result.Errors.Add(ex.Message); }
        }

        // 3) schema de cada banco (uma consulta por banco, so com as tabelas dos scripts)
        var dbTables = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var itemDb = new Dictionary<WatchItem, string>();
        // cada pasta so confere o DDL da sua versao (ex.: a 40.5 nao e cobrada por DDL que o Diario guardou so para 379.48.02.30)
        var itemObjects = new Dictionary<WatchItem, IReadOnlyList<DdlObject>>();
        var parseCache = new Dictionary<string, IReadOnlyList<DdlObject>>();
        foreach (var w in state.Watch)
        {
            if (!scripts.TryGetValue(w.Req, out var sres) || sres.Script is null) continue;
            var text = sres.Script.TextFor(DdlVersionKeys.For(w.Folder));
            if (!parseCache.TryGetValue(text, out var objs)) parseCache[text] = objs = DdlParser.Parse(text);
            itemObjects[w] = objs;
            if (objs.Count == 0) continue;
            var db = resolver.ResolveDatabase(w.Folder);
            if (db is null) continue;
            itemDb[w] = db;
            if (!dbTables.TryGetValue(db, out var set)) dbTables[db] = set = new(StringComparer.OrdinalIgnoreCase);
            foreach (var o in objs.Where(o => o.Table.Length > 0)) set.Add(o.Table);
        }
        var schemas = new Dictionary<string, DbSchema>(StringComparer.OrdinalIgnoreCase);
        foreach (var (db, tables) in dbTables)
        {
            ct.ThrowIfCancellationRequested();
            try { schemas[db] = await schemaInspector.LoadAsync(db, tables, ct); }
            catch (SchemaException ex) { result.Errors.Add(ex.Message); }
        }

        // 4) classificar e decidir o que avisar
        var reported = new HashSet<int>();
        var failedAtLimit = new List<(int Req, string Reason)>();
        var tolerance = Math.Max(1, options.SourceFailureTolerance);
        var noScript = new Dictionary<int, List<WatchItem>>();
        var done = new List<WatchItem>();
        foreach (var w in state.Watch.OrderBy(w => w.Req).ThenBy(w => w.Folder, StringComparer.OrdinalIgnoreCase).ToList())
        {
            var version = VersionDatabaseMapper.LastSegment(w.Folder);
            var previousSignature = w.HasPending ? w.Signature : null;   // para registrar quando a pendencia for resolvida
            if (!scripts.TryGetValue(w.Req, out var sr)) continue; // falha ao ler a fonte: tenta na proxima

            if (sr.Script is null && sr.SourceFailed)
            {
                // nao deu para ler (rede, permissao): nao e "sem script". Tenta de novo na proxima varredura e so avisa se persistir
                w.FailCount++;
                if (w.FailCount == tolerance) failedAtLimit.Add((w.Req, sr.Warnings.FirstOrDefault() ?? "motivo nao informado"));
                continue;
            }
            w.FailCount = 0;

            if (sr.Script is null && sr.NoDdl)
            {
                // o Diario disse que o req nao tem DDL (a maioria): silencio, mas reconfere por um tempo caso o DDL entre depois
                w.Signature = NoDdlSignature;
                if (now - w.Date > TimeSpan.FromDays(Math.Max(1, options.NoDdlGraceDays))) done.Add(w);
                continue;
            }

            if (sr.Script is null)
            {
                if (w.Signature != NoScriptSignature || repeatNotified)
                {
                    if (!noScript.TryGetValue(w.Req, out var l2)) noScript[w.Req] = l2 = [];
                    l2.Add(w);
                    w.Signature = NoScriptSignature;
                    reported.Add(w.Req);
                }
                continue;
            }

            if (itemObjects.TryGetValue(w, out var wanted) && wanted.Count == 0)
            {
                done.Add(w);   // o req nao tem DDL para a versao desta pasta: nada a conferir nem a avisar
                continue;
            }

            if (!itemDb.TryGetValue(w, out var db))
            {
                if (w.Signature != UnmappedSignature || repeatNotified)
                {
                    var expected = resolver.ExpectedDatabase(w.Folder);
                    result.Warnings.Add(expected is null
                        ? $"Req {w.Req}: a pasta {version} nao tem banco modelo (adicione o prefixo no VersionMap); nao foi conferida."
                        : $"Req {w.Req}: sem banco modelo para a pasta {version} (esperado {expected}); nao foi conferida.");
                    w.Signature = UnmappedSignature;
                    reported.Add(w.Req);
                }
                continue;
            }
            if (!schemas.TryGetValue(db, out var schema)) continue; // erro ja registrado

            var results = ObjectClassifier.Classify(itemObjects[w], schema);
            var signature = db + "|" + string.Join(";", results.Select(r => $"{r.Object.Kind}:{r.DisplayName}={r.Status}").OrderBy(s => s, StringComparer.Ordinal));
            var anyPending = results.Any(r => r.Status == ObjectStatus.Pending);
            var onlyApplied = results.All(r => r.Status == ObjectStatus.Applied);

            if (signature != w.Signature || repeatNotified)
            {
                w.Signature = signature;
                if (!onlyApplied)
                {
                    foreach (var r in results)
                        result.Rows.Add(new ReportRow(w.Req, version, db, r, w.Revision, w.Author, w.Date, scripts.GetValueOrDefault(w.Req)?.Script?.Status));
                    reported.Add(w.Req);
                }
            }
            if (!anyPending && previousSignature is not null && onlyApplied) state.RecordApplied(w, previousSignature, now);
            if (!anyPending) done.Add(w); // tudo aplicado ou so conferencia manual: ja avisou, sai do acompanhamento
        }
        foreach (var w in done) state.Watch.Remove(w);

        if (failedAtLimit.Count > 0)
        {
            var reqs = failedAtLimit.Select(f => f.Req).Distinct().OrderBy(r => r).ToList();
            result.Errors.Add($"Nao foi possivel ler o script de {reqs.Count} req(s) em {tolerance} varreduras seguidas " +
                              $"({string.Join(", ", reqs.Take(15))}{(reqs.Count > 15 ? ", ..." : "")}). Motivo: {failedAtLimit[0].Reason}");
        }

        foreach (var (req, items) in noScript.OrderBy(k => k.Key))
        {
            var last = items.OrderByDescending(i => i.Revision).First();
            result.NoScript.Add(new NoScriptReq(req, items.Select(i => VersionDatabaseMapper.LastSegment(i.Folder)).ToList(), last.Revision, last.Author));
        }

        // avisos de leitura dos scripts: so dos reqs que entraram no relatorio ou sao novos
        foreach (var (req, sr) in scripts.OrderBy(k => k.Key))
            if (sr.Script is null && sr.SourceFailed) continue;   // falha silenciosa: o motivo so sai se persistir
            else if (reported.Contains(req) || fresh.Any(f => f.Item1 == req))
                result.Warnings.AddRange(sr.Warnings.Select(x => $"Req {req}: {x}"));
        if (result.HasContent) result.Warnings.AddRange(extraWarnings);

        stateStore.Save(state);
        return result;
    }
}
