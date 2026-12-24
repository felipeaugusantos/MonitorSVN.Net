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
public sealed class ReqExplainer(
    DdlMonitorOptions options,
    ISvnClient svn,
    IDdlSource source,
    ISchemaInspector inspector,
    IDatabaseResolver resolver,
    IStateStore stateStore)
{
    private const int MaxLines = 80;

    public async Task<string> ExplainAsync(int req, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var state = stateStore.Load();
        sb.AppendLine($"== REQ {req} ==");

        // 1) commits
        sb.AppendLine().AppendLine("1) Commits com \"Req. " + req + "\" nas pastas monitoradas");
        var versionFolders = new Dictionary<string, SvnCommit>(StringComparer.OrdinalIgnoreCase);
        var anyCommit = false;
        foreach (var folder in options.Svn.Folders)
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<SvnCommit> commits;
            try { commits = await svn.FindReqAsync(folder, req, ct); }
            catch (SvnException ex) { sb.AppendLine($"  ERRO ao consultar {VersionDatabaseMapper.LastSegment(folder)}: {ex.Message}"); continue; }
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
            return sb.ToString();
        }
        foreach (var w in sr.Warnings) sb.AppendLine("  Aviso: " + w);
        if (sr.Script is null)
        {
            sb.AppendLine(sr.SourceFailed
                ? "  Nao foi possivel ler o DDL (falha da fonte): o monitor tenta de novo a cada varredura."
                : sr.NoDdl ? "  O Diario diz que o req nao tem DDL (nem scripts livres)." : "  Sem script cadastrado.");
            return sb.ToString();
        }
        sb.AppendLine("  Origem: " + sr.Script.Origin);
        if (sr.Script.Status is { } st) sb.AppendLine($"  Situacao da alteracao no Diario: {st} (o DDL pode mudar ate a alteracao ser baixada).");
        if (sr.Script.Parts is null) sb.AppendLine($"  Texto unico, vale para todas as pastas ({DdlParser.Parse(sr.Script.Text).Count} objeto(s)).");
        else
            foreach (var p in sr.Script.Parts)
                sb.AppendLine($"  Trecho {(p.Version is null ? "(sem versao: vale para todas as pastas)" : "versao do DDL " + p.Version)}: {DdlParser.Parse(p.Text).Count} objeto(s)");

        // 4) por pasta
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
                continue;
            }

            var keys = DdlVersionKeys.For(folder);
            sb.AppendLine("    Versoes do DDL que valem: " + (keys is null ? "formato de pasta desconhecido (sem filtro, confere tudo)" : string.Join(", ", keys)));
            var text = sr.Script.TextFor(keys);
            var objs = DdlParser.Parse(text);
            if (objs.Count == 0)
            {
                sb.AppendLine("    Nenhum DDL do req vale para esta pasta: ela nao e cobrada.");
                continue;
            }

            var db = resolver.ResolveDatabase(folder);
            if (db is null)
            {
                var expected = resolver.ExpectedDatabase(folder);
                sb.AppendLine("    Sem banco modelo" + (expected is null ? "." : $" (esperado {expected})."));
                continue;
            }
            sb.AppendLine("    Banco modelo: " + db);

            DbSchema schema;
            try { schema = await inspector.LoadAsync(db, objs.Where(o => o.Table.Length > 0).Select(o => o.Table).ToHashSet(StringComparer.OrdinalIgnoreCase), ct); }
            catch (SchemaException ex) { sb.AppendLine("    ERRO: " + ex.Message); continue; }

            var results = ObjectClassifier.Classify(objs, schema);
            var pending = results.Where(r => r.Status == ObjectStatus.Pending).ToList();
            var manual = results.Where(r => r.Status == ObjectStatus.NotVerifiable).ToList();
            var applied = results.Count(r => r.Status == ObjectStatus.Applied);
            sb.AppendLine($"    {results.Count} objeto(s): {applied} aplicado(s), {pending.Count} pendente(s), {manual.Count} nao verificavel(is).");
            foreach (var r in pending.Take(MaxLines)) sb.AppendLine($"    [Pendente] {r.TypeName} {r.DisplayName}  ({r.Detail})");
            if (pending.Count > MaxLines) sb.AppendLine($"    ... e mais {pending.Count - MaxLines} pendente(s)");
            foreach (var r in manual.Take(MaxLines)) sb.AppendLine($"    [Conferir a mao] {r.DisplayName}  ({r.Detail})");
            sb.AppendLine("    Decisao: " + (pending.Count > 0
                ? "ha pendencia: o monitor avisa uma vez (e de novo se o resultado mudar)."
                : manual.Count > 0 ? "so conferencia manual: avisa uma vez e sai da lista." : "tudo aplicado: nada a avisar."));
        }
        return sb.ToString();
    }

    private static string Short(string? s) => string.IsNullOrEmpty(s) ? "(nenhum)" : s.Length > 40 ? s[..40] + "..." : s;
}
