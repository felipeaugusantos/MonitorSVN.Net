using System.Globalization;
using System.Text;
using DdlMonitor.Configuration;
using DdlMonitor.Database;
using DdlMonitor.Parsing;
using DdlMonitor.Scripts;
using DdlMonitor.State;
using DdlMonitor.Svn;

namespace DdlMonitor.Analysis;

/// <summary>
/// Conta, so lendo, o que o monitor faz com um req: onde foi commitado, de onde vem o DDL, qual DDL vale para cada pasta,
/// em que banco e conferido e o resultado de cada objeto. Nao grava estado nem avisa ninguem.
/// </summary>
/// <summary>Situacao geral de um req, para a faixa de resumo da tela.</summary>
public enum ReqStatus { Unknown, Pending, ManualOnly, Applied, Ignored, NoDdl, NoScript, NoCommit, Error }

/// <summary>Resultado de uma pasta de versao na explicacao (contagens, para o resumo).</summary>
public sealed record FolderSummary(string Folder, string? Database, int Pending, int Applied, int Manual, string? Note = null);

/// <summary>Resumo estruturado da explicacao: o texto completo continua sendo a fonte de detalhe.</summary>
public sealed class ReqSummary
{
    public ReqStatus Status { get; set; } = ReqStatus.Unknown;
    public List<FolderSummary> Folders { get; } = [];
    public int Pending => Folders.Sum(f => f.Pending);
    public int Applied => Folders.Sum(f => f.Applied);
    public int Manual => Folders.Sum(f => f.Manual);
}

public sealed class ReqExplainer(
    DdlMonitorOptions options,
    ISvnClient svn,
    IDdlSource source,
    ISchemaInspector inspector,
    IDatabaseResolver resolver,
    IStateStore stateStore)
{
    private const int MaxLines = 80;
    private const int SvnParallelism = 4;

    /// <summary>
    /// Procura o req em todas as pastas monitoradas, ate <see cref="SvnParallelism"/> consultas de cada vez (o svn log --search e a parte
    /// lenta). A ordem do resultado e a das pastas; erro de uma pasta vira texto, sem derrubar as outras.
    /// </summary>
    private async Task<List<(string Folder, IReadOnlyList<SvnCommit> Commits, string? Error)>> FindAllAsync(int req, CancellationToken ct)
    {
        using var gate = new SemaphoreSlim(SvnParallelism);
        var tasks = options.Svn.Folders.Select(async folder =>
        {
            await gate.WaitAsync(ct);
            try
            {
                try { return (folder, await svn.FindReqAsync(folder, req, ct), (string?)null); }
                catch (SvnException ex) { return (folder, (IReadOnlyList<SvnCommit>)[], ex.Message); }
            }
            finally { gate.Release(); }
        }).ToList();
        return (await Task.WhenAll(tasks)).ToList();
    }

    /// <summary>
    /// Le cada banco modelo uma vez so, com as tabelas de todas as pastas que usam o banco, e todos os bancos ao mesmo tempo
    /// (antes era uma leitura por pasta, em fila). O resultado e uma tarefa por banco; quem usa espera so a que precisa.
    /// </summary>
    private Dictionary<string, Task<DbSchema>> StartSchemaLoads(IEnumerable<string> folders, int req, DdlScript script, MonitorState state, CancellationToken ct)
    {
        var tables = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders)
        {
            if (state.FindRule(req, folder) is not null) continue;
            var objs = DdlParser.Parse(script.TextFor(DdlVersionKeys.For(folder)));
            if (objs.Count == 0) continue;
            var db = resolver.ResolveDatabase(folder);
            if (db is null) continue;
            if (!tables.TryGetValue(db, out var set)) tables[db] = set = new(StringComparer.OrdinalIgnoreCase);
            foreach (var o in objs.Where(o => o.Table.Length > 0)) set.Add(o.Table);
        }
        return tables.ToDictionary(kv => kv.Key, kv => Task.Run(() => inspector.LoadAsync(kv.Key, kv.Value, ct), ct), StringComparer.OrdinalIgnoreCase);
    }

    public async Task<string> ExplainAsync(int req, CancellationToken ct) => (await ExplainWithSummaryAsync(req, ct)).Text;

    public async Task<(string Text, ReqSummary Summary)> ExplainWithSummaryAsync(int req, CancellationToken ct)
    {
        var summary = new ReqSummary();
        var text = await ExplainCoreAsync(req, summary, ct);
        if (summary.Status == ReqStatus.Unknown)
            summary.Status = summary.Pending > 0 ? ReqStatus.Pending
                : summary.Manual > 0 ? ReqStatus.ManualOnly
                : summary.Folders.Any(f => f.Applied > 0) ? ReqStatus.Applied
                : summary.Folders.Count > 0 && summary.Folders.All(f => f.Note is not null && f.Note.StartsWith("ignorado", StringComparison.Ordinal)) ? ReqStatus.Ignored
                : ReqStatus.NoDdl;
        return (text, summary);
    }

    private async Task<string> ExplainCoreAsync(int req, ReqSummary summary, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var state = stateStore.Load();
        sb.AppendLine($"== REQ {req} ==");

        // 1) commits
        sb.AppendLine().AppendLine("1) Commits com \"Req. " + req + "\" nas pastas monitoradas");
        var versionFolders = new Dictionary<string, SvnCommit>(StringComparer.OrdinalIgnoreCase);
        var anyCommit = false;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        foreach (var (folder, commits, error) in await FindAllAsync(req, ct))
        {
            if (error is not null) { sb.AppendLine($"  ERRO ao consultar {VersionDatabaseMapper.LastSegment(folder)}: {error}"); continue; }
            foreach (var c in commits.Where(c => c.Req == req).OrderBy(c => c.Revision))
            {
                var versions = SvnVersionFolders.Expand(folder, c);
                if (versions.Count == 0) continue;
                anyCommit = true;
                sb.AppendLine($"  r{c.Revision} {c.Author} {c.Date.LocalDateTime:yyyy-MM-dd HH:mm}  ->  {string.Join(", ", versions.Select(VersionDatabaseMapper.LastSegment))}");
                foreach (var v in versions) if (!versionFolders.TryGetValue(v, out var old) || c.Revision > old.Revision) versionFolders[v] = c;
            }
        }
        if (!anyCommit) sb.AppendLine("  Nenhum commit encontrado nas pastas monitoradas.");
        if (!anyCommit && !state.Watch.Any(w => w.Req == req)) summary.Status = ReqStatus.NoCommit;
        foreach (var w in state.Watch.Where(w => w.Req == req))
            if (!versionFolders.ContainsKey(w.Folder))
                versionFolders[w.Folder] = new SvnCommit(w.Revision, w.Author, w.Date, "", []);

        // 2) estado
        sb.AppendLine().AppendLine("2) No acompanhamento do monitor");
        var watch = state.Watch.Where(w => w.Req == req).OrderBy(w => w.Folder, StringComparer.OrdinalIgnoreCase).ToList();
        if (watch.Count == 0) sb.AppendLine("  Nao esta em acompanhamento (nunca visto, ja resolvido ou ignorado).");
        foreach (var w in watch)
            sb.AppendLine($"  {VersionDatabaseMapper.LastSegment(w.Folder)}: r{w.Revision}, falhas seguidas da fonte: {w.FailCount}, ultimo aviso: {Short(w.Signature)}");
        foreach (var r in state.Ignored.Where(r => r.Req == req))
            sb.AppendLine($"  IGNORADO {(r.Folder is null ? "em todas as pastas" : "na pasta " + r.Folder)} desde {r.Date.LocalDateTime:yyyy-MM-dd}{(r.Note.Length > 0 ? " (" + r.Note + ")" : "")}");

        // 3) DDL
        sb.AppendLine().AppendLine("3) DDL do req");
        DdlScriptResult sr;
        try { sr = await source.GetAsync(req, ct); }
        catch (DdlSourceException ex)
        {
            sb.AppendLine("  ERRO ao ler o DDL: " + ex.Message);
            summary.Status = ReqStatus.Error;
            return sb.ToString();
        }
        foreach (var w in sr.Warnings) sb.AppendLine("  Aviso: " + w);
        if (sr.Script is null)
        {
            sb.AppendLine(sr.SourceFailed
                ? "  Nao foi possivel ler o DDL (falha da fonte): o monitor tenta de novo a cada varredura."
                : sr.NoDdl ? "  O Diario diz que o req nao tem DDL (nem scripts livres)." : "  Sem script cadastrado.");
            if (summary.Status != ReqStatus.NoCommit)
                summary.Status = sr.SourceFailed ? ReqStatus.Error : sr.NoDdl ? ReqStatus.NoDdl : ReqStatus.NoScript;
            return sb.ToString();
        }
        sb.AppendLine("  Origem: " + sr.Script.Origin);
        if (sr.Script.Status is { } st) sb.AppendLine($"  Situacao da alteracao no Diario: {st} (o DDL pode mudar ate a alteracao ser baixada).");
        if (sr.Script.Parts is null) sb.AppendLine($"  Texto unico, vale para todas as pastas ({DdlParser.Parse(sr.Script.Text).Count} objeto(s)).");
        else
            foreach (var p in sr.Script.Parts)
                sb.AppendLine($"  Trecho {(p.Version is null ? "(sem versao: vale para todas as pastas)" : "versao do DDL " + p.Version)}: {DdlParser.Parse(p.Text).Count} objeto(s)");

        // 4) por pasta
        var svnTime = clock.Elapsed;
        var loads = StartSchemaLoads(versionFolders.Keys, req, sr.Script, state, ct);
        sb.AppendLine().AppendLine("4) Conferencia por pasta");
        if (versionFolders.Count == 0) sb.AppendLine("  Nenhuma pasta de versao para conferir.");
        foreach (var (folder, commit) in versionFolders.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var name = VersionDatabaseMapper.LastSegment(folder);
            sb.AppendLine().AppendLine($"  Pasta {name} (r{commit.Revision})");

            if (state.FindRule(req, folder) is { } rule)
            {
                sb.AppendLine($"    IGNORADO ({(rule.Note.Length > 0 ? rule.Note : "sem motivo")}). O monitor nao confere nem avisa esta pasta.");
                summary.Folders.Add(new FolderSummary(name, null, 0, 0, 0, "ignorado"));
                continue;
            }

            var keys = DdlVersionKeys.For(folder);
            sb.AppendLine("    Versoes do DDL que valem: " + (keys is null ? "formato de pasta desconhecido (sem filtro, confere tudo)" : string.Join(", ", keys)));
            var text = sr.Script.TextFor(keys);
            var objs = DdlParser.Parse(text);
            if (objs.Count == 0)
            {
                sb.AppendLine("    Nenhum DDL do req vale para esta pasta: ela nao e cobrada.");
                summary.Folders.Add(new FolderSummary(name, null, 0, 0, 0, "sem DDL para esta pasta"));
                continue;
            }

            var db = resolver.ResolveDatabase(folder);
            if (db is null)
            {
                var expected = resolver.ExpectedDatabase(folder);
                sb.AppendLine("    Sem banco modelo" + (expected is null ? "." : $" (esperado {expected})."));
                summary.Folders.Add(new FolderSummary(name, null, 0, 0, 0, "sem banco modelo" + (expected is null ? "" : $" (esperado {expected})")));
                continue;
            }
            sb.AppendLine("    Banco modelo: " + db);

            DbSchema schema;
            try { schema = await loads[db]; }
            catch (SchemaException ex)
            {
                sb.AppendLine("    ERRO: " + ex.Message);
                summary.Folders.Add(new FolderSummary(name, db, 0, 0, 0, "erro: " + ex.Message));
                continue;
            }

            var results = ObjectClassifier.Classify(objs, schema);
            var pending = results.Where(r => r.Status == ObjectStatus.Pending).ToList();
            var manual = results.Where(r => r.Status == ObjectStatus.NotVerifiable).ToList();
            var applied = results.Count(r => r.Status == ObjectStatus.Applied);
            summary.Folders.Add(new FolderSummary(name, db, pending.Count, applied, manual.Count));
            sb.AppendLine($"    {results.Count} objeto(s): {applied} aplicado(s), {pending.Count} pendente(s), {manual.Count} nao verificavel(is).");
            foreach (var r in pending.Take(MaxLines)) sb.AppendLine($"    [Pendente] {r.TypeName} {r.DisplayName}  ({r.Detail})");
            if (pending.Count > MaxLines) sb.AppendLine($"    ... e mais {pending.Count - MaxLines} pendente(s)");
            foreach (var r in manual.Take(MaxLines)) sb.AppendLine($"    [Conferir a mao] {r.DisplayName}  ({r.Detail})");
            sb.AppendLine("    Decisao: " + (pending.Count > 0
                ? "ha pendencia: o monitor avisa uma vez (e de novo se o resultado mudar)."
                : manual.Count > 0 ? "so conferencia manual: avisa uma vez e sai da lista." : "tudo aplicado: nada a avisar."));
        }
        sb.AppendLine().AppendLine($"Tempo: {clock.Elapsed.TotalSeconds:0.0} s (consulta ao SVN: {svnTime.TotalSeconds:0.0} s).");
        return sb.ToString();
    }

    /// <summary>
    /// Confere o req em cada pasta de versao (so lendo) e devolve as linhas no mesmo formato do relatorio, para gerar o arquivo .sql
    /// dos pendentes na hora, sem esperar um aviso. <paramref name="notes"/> diz, em texto, por que nao houve linhas (sem commit,
    /// sem DDL, ignorado, sem banco modelo...).
    /// </summary>
    /// <param name="fromStateOnly">Usa so as pastas que o monitor ja tem em acompanhamento para o req, sem procurar no SVN (rapido; para gerar o script dos pendentes).</param>
    public async Task<(RunResult Result, List<string> Notes)> GenerateAsync(int req, DateTimeOffset now, CancellationToken ct, bool fromStateOnly = false)
    {
        var result = new RunResult { At = now };
        var notes = new List<string>();
        var state = stateStore.Load();

        var versionFolders = new Dictionary<string, SvnCommit>(StringComparer.OrdinalIgnoreCase);
        if (!fromStateOnly)
        foreach (var (folder, commits, error) in await FindAllAsync(req, ct))
        {
            if (error is not null) { notes.Add($"Erro ao consultar {VersionDatabaseMapper.LastSegment(folder)}: {error}"); continue; }
            foreach (var c in commits.Where(c => c.Req == req).OrderBy(c => c.Revision))
                foreach (var v in SvnVersionFolders.Expand(folder, c))
                    if (!versionFolders.TryGetValue(v, out var old) || c.Revision > old.Revision) versionFolders[v] = c;
        }
        foreach (var w in state.Watch.Where(w => w.Req == req))
            if (!versionFolders.ContainsKey(w.Folder))
                versionFolders[w.Folder] = new SvnCommit(w.Revision, w.Author, w.Date, "", []);
        if (versionFolders.Count == 0) { notes.Add("Nenhum commit do req nas pastas monitoradas."); return (result, notes); }

        DdlScriptResult sr;
        try { sr = await source.GetAsync(req, ct); }
        catch (DdlSourceException ex) { notes.Add("Erro ao ler o DDL: " + ex.Message); return (result, notes); }
        if (sr.Script is null)
        {
            notes.Add(sr.SourceFailed ? "Nao foi possivel ler o DDL (falha da fonte)." : sr.NoDdl ? "O Diario diz que o req nao tem DDL." : "Sem script cadastrado.");
            return (result, notes);
        }

        var loads = StartSchemaLoads(versionFolders.Keys, req, sr.Script, state, ct);
        foreach (var (folder, commit) in versionFolders.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var name = VersionDatabaseMapper.LastSegment(folder);
            if (state.FindRule(req, folder) is not null) { notes.Add($"{name}: req ignorado nesta pasta."); continue; }

            var objs = DdlParser.Parse(sr.Script.TextFor(DdlVersionKeys.For(folder)));
            if (objs.Count == 0) { notes.Add($"{name}: nenhum DDL do req vale para esta pasta."); continue; }

            var db = resolver.ResolveDatabase(folder);
            if (db is null) { notes.Add($"{name}: sem banco modelo" + (resolver.ExpectedDatabase(folder) is { } e ? $" (esperado {e})." : ".")); continue; }

            DbSchema schema;
            try { schema = await loads[db]; }
            catch (SchemaException ex) { notes.Add($"{name}: {ex.Message}"); continue; }

            foreach (var r in ObjectClassifier.Classify(objs, schema))
                result.Rows.Add(new ReportRow(req, name, db, r, commit.Revision, commit.Author, commit.Date, sr.Script.Status));
        }
        return (result, notes);
    }

    private static string Short(string? s) => string.IsNullOrEmpty(s) ? "(nenhum)" : s.Length > 40 ? s[..40] + "..." : s;
}
