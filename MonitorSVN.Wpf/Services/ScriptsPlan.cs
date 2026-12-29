using System.Text;
using System.Text.RegularExpressions;

namespace MonitorSVN.Services;

/// <summary>Um comando de um script que usa uma tabela que so outro script (ainda pendente) cria.</summary>
public sealed record ScriptDependency(string Table, string CreatedBy);

/// <summary>Diferenca entre duas varreduras (so conta o que mudou; nada vai ao banco).</summary>
public sealed record ScanDelta(int New, int Gone, int NowApplied, int Changed, int Total);

/// <summary>Termos de busca da tela: texto livre e os operadores tabela:, situação:, banco:, versão: e texto:.</summary>
public sealed record ScriptSearchSpec(List<string> Free, List<string> Tables, List<string> Statuses, List<string> Databases,
    List<string> Versions, List<string> Texts)
{
    public bool IsEmpty => Free.Count + Tables.Count + Statuses.Count + Databases.Count + Versions.Count + Texts.Count == 0;
    /// <summary>Precisa ler o conteudo dos arquivos (operador texto:).</summary>
    public bool NeedsText => Texts.Count > 0;
}

/// <summary>Um trecho do .sql da previa: o cabecalho "-- ===== script =====" e os comandos abaixo dele.</summary>
public sealed record PreviewSection(string Title, string Text, int Commands, int Destructive);

/// <summary>
/// Regras da tela Scripts a rodar que nao dependem de WPF: ordem de execucao e dependencias entre scripts, comparacao
/// entre varreduras, conjuntos de versoes, agrupamento, busca e previa do .sql. So texto e contas: nada toca em banco.
/// </summary>
public static class ScriptsPlan
{
    // ------------------------------------------------------------ agrupamento
    public static readonly string[] GroupModes = { "Sem grupo", "Versão", "Situação", "Banco", "Tabela principal" };

    /// <summary>Propriedade de <see cref="ScriptRow"/> usada para agrupar (null = sem grupo).</summary>
    public static string? GroupProperty(int mode) => mode switch
    {
        1 => nameof(ScriptRow.Version),
        2 => nameof(ScriptRow.Status),
        3 => nameof(ScriptRow.DatabaseText),
        4 => nameof(ScriptRow.MainTableText),
        _ => null
    };

    public static string GroupHeader(int mode, string name, int count) =>
        $"{(mode == 1 ? "Versão " : "")}{(string.IsNullOrWhiteSpace(name) ? "(nenhuma)" : name)} — {count:N0} script{(count == 1 ? "" : "s")}";

    /// <summary>Tabela que mais aparece nos comandos que ainda faltam do script ("" quando nao ha).</summary>
    public static string MainTable(ScriptRow r)
    {
        if (r.Duplicate || r.Check is null) return "";
        var tables = r.Check.Commands.Where(c => c.PendingMissing || c.PendingUnverifiable || c.PendingTableAbsent)
            .Select(c => c.Cmd.Table).Where(t => !string.IsNullOrEmpty(t)).Select(t => t!.ToUpperInvariant()).ToList();
        if (tables.Count == 0)
            tables = r.Check.Commands.Select(c => c.Cmd.Table).Where(t => !string.IsNullOrEmpty(t)).Select(t => t!.ToUpperInvariant()).ToList();
        return tables.GroupBy(t => t).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key).FirstOrDefault() ?? "";
    }

    // ------------------------------------------------------------ ordem e dependencias
    private static string Key(ScriptRow r) => r.Path + "|" + r.Version + "|" + r.Name;

    /// <summary>Dependencias dos scripts pendentes: usa uma tabela que nao existe no banco e que outro script pendente cria.</summary>
    public static Dictionary<string, List<ScriptDependency>> Dependencies(IEnumerable<ScriptRow> rows)
    {
        var live = rows.Where(r => !r.Duplicate && r.RunMark is null && r.Check is not null).ToList();
        var creators = new Dictionary<(string Db, string Table), ScriptRow>();
        foreach (var r in live)
            foreach (var c in r.Check!.Commands.Where(c => c.Cmd.Kind == SqlKind.CreateTable && c.PendingMissing && c.Cmd.Table is not null))
                creators.TryAdd((r.Database ?? "", c.Cmd.Table!.ToUpperInvariant()), r);
        var result = new Dictionary<string, List<ScriptDependency>>();
        foreach (var r in live)
            foreach (var c in r.Check!.Commands.Where(c => c.NoTableInDb && c.Cmd.Kind != SqlKind.CreateTable && c.Cmd.Table is not null))
            {
                if (!creators.TryGetValue((r.Database ?? "", c.Cmd.Table!.ToUpperInvariant()), out var maker) || ReferenceEquals(maker, r)) continue;
                if (!result.TryGetValue(Key(r), out var list)) result[Key(r)] = list = new();
                if (!list.Any(d => d.Table.Equals(c.Cmd.Table, StringComparison.OrdinalIgnoreCase)))
                    list.Add(new ScriptDependency(c.Cmd.Table!, maker.Name));
            }
        return result;
    }

    public static IReadOnlyList<ScriptDependency> DependenciesOf(Dictionary<string, List<ScriptDependency>> all, ScriptRow r) =>
        all.TryGetValue(Key(r), out var l) ? l : Array.Empty<ScriptDependency>();

    public static string DependencyText(IReadOnlyList<ScriptDependency> deps) =>
        deps.Count == 0 ? "" : "Rode antes: " + string.Join("; ", deps.Select(d => $"{d.CreatedBy} (cria {d.Table})"));

    /// <summary>Versoes da mais antiga para a mais nova, comparando os numeros.</summary>
    private static List<string> OldestFirst(IEnumerable<string> versions) => ScriptsView.OrderVersions(versions.Distinct(StringComparer.OrdinalIgnoreCase)).AsEnumerable().Reverse().ToList();

    /// <summary>Fila do assistente: scripts que ainda tem o que rodar, por versao (da mais antiga) e numero, com quem cria uma tabela antes de quem a usa.</summary>
    public static List<ScriptRow> RunQueue(IEnumerable<ScriptRow> rows, bool includeUnverifiable = true)
    {
        var all = rows.ToList();
        var allDeps = Dependencies(all);
        var pending = all.Where(r => (r.NeedsRun(includeUnverifiable) && ScriptsView.PendingCommands(r) > 0) || allDeps.ContainsKey(Key(r))).ToList();
        var versions = OldestFirst(pending.Select(r => r.Version));
        var ordered = pending.OrderBy(r => versions.IndexOf(r.Version)).ThenBy(r => r.Number ?? int.MaxValue)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var deps = Dependencies(ordered);
        var byName = ordered.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var done = new HashSet<string>();
        var result = new List<ScriptRow>();
        void Add(ScriptRow r, int depth)
        {
            if (!done.Add(Key(r))) return;
            if (depth < 20)
                foreach (var d in DependenciesOf(deps, r))
                    if (byName.TryGetValue(d.CreatedBy, out var maker)) Add(maker, depth + 1);
            result.Add(r);
        }
        foreach (var r in ordered) Add(r, 0);
        return result;
    }

    public static string QueueProgress(int done, int total) => total == 0 ? "Nada na fila" : $"{Math.Min(done, total):N0} de {total:N0}";

    // ------------------------------------------------------------ varreduras
    /// <summary>Foto da varredura: versao|nome|tamanho -> situacao.</summary>
    public static Dictionary<string, string> Snapshot(IEnumerable<ScriptRow> rows)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in rows) d[r.Version + "|" + r.Name + "|" + r.Size] = r.Status;
        return d;
    }

    public static ScanDelta Compare(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> now)
    {
        int added = 0, applied = 0, changed = 0;
        foreach (var (k, st) in now)
        {
            if (!before.TryGetValue(k, out var old)) { added++; continue; }
            if (old == st) continue;
            if (st is "Já aplicado" or "Já rodado") applied++; else changed++;
        }
        var gone = before.Keys.Count(k => !now.ContainsKey(k));
        return new ScanDelta(added, gone, applied, changed, now.Count);
    }

    public static string DeltaText(ScanDelta d, TimeSpan ago)
    {
        var parts = new List<string>();
        if (d.New > 0) parts.Add($"{d.New:N0} novo(s)");
        if (d.NowApplied > 0) parts.Add($"{d.NowApplied:N0} viraram Já aplicado");
        if (d.Changed > 0) parts.Add($"{d.Changed:N0} mudaram de situação");
        if (d.Gone > 0) parts.Add($"{d.Gone:N0} sumiram");
        var when = ago.TotalMinutes < 1 ? "há instantes" : ago.TotalHours < 1 ? $"há {(int)ago.TotalMinutes} min" : $"há {(int)ago.TotalHours} h";
        return parts.Count == 0 ? $"Desde a última varredura ({when}): nada mudou." : $"Desde a última varredura ({when}): " + string.Join(", ", parts) + ".";
    }

    /// <summary>Tempo que falta, estimado pelo ritmo ate agora ("~25 s restantes"); vazio quando ainda nao da para estimar.</summary>
    public static string Remaining(int done, int total, TimeSpan elapsed)
    {
        if (done <= 0 || total <= done || elapsed.TotalSeconds < 2) return "";
        var secs = elapsed.TotalSeconds / done * (total - done);
        return secs < 90 ? $"~{Math.Max(1, (int)Math.Round(secs))} s restantes" : $"~{(int)Math.Round(secs / 60)} min restantes";
    }

    // ------------------------------------------------------------ conjuntos de versoes
    /// <summary>Guarda (ou troca) um conjunto: nome -> versao -> banco (vazio = automatico). Sem senha.</summary>
    public static void SaveSet(Dictionary<string, Dictionary<string, string>> sets, string name, IEnumerable<(string Version, string Database)> versions)
    {
        name = name.Trim();
        if (name.Length == 0) return;
        var existing = sets.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) sets.Remove(existing);
        sets[name] = versions.GroupBy(v => v.Version, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Database, StringComparer.OrdinalIgnoreCase);
    }

    public static string SetLabel(string name, int versions) => $"{name} ({versions:N0} versão(ões))";

    // ------------------------------------------------------------ busca
    private static readonly Regex Operator = new(@"(?<op>tabela|situa(?:ç|c)(?:ã|a)o|banco|vers(?:ã|a)o|texto)\s*:\s*(?:""(?<q>[^""]*)""|(?<v>\S+))",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static ScriptSearchSpec ParseSearch(string text)
    {
        var spec = new ScriptSearchSpec(new(), new(), new(), new(), new(), new());
        var rest = Operator.Replace(text ?? "", m =>
        {
            var v = (m.Groups["q"].Success ? m.Groups["q"].Value : m.Groups["v"].Value).Trim();
            if (v.Length == 0) return " ";
            var op = m.Groups["op"].Value.ToLowerInvariant();
            if (op == "tabela") spec.Tables.Add(v);
            else if (op.StartsWith("situa")) spec.Statuses.Add(v);
            else if (op == "banco") spec.Databases.Add(v);
            else if (op.StartsWith("vers")) spec.Versions.Add(v);
            else spec.Texts.Add(v);
            return " ";
        });
        spec.Free.AddRange(rest.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return spec;
    }

    private static bool Has(string? s, string q) => s?.Contains(q, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Todos os termos precisam bater. <paramref name="text"/> e o conteudo do .sql (null quando ainda nao foi lido).</summary>
    public static bool Matches(ScriptRow r, ScriptSearchSpec spec, string? text)
    {
        foreach (var f in spec.Free)
            if (!(Has(r.Name, f) || Has(r.Version, f) || Has(r.Summary, f))) return false;
        foreach (var t in spec.Tables)
            if (!(r.Check?.Commands.Any(c => Has(c.Cmd.Table, t)) ?? false)) return false;
        foreach (var s in spec.Statuses)
            if (!Has(r.Status, s)) return false;
        foreach (var d in spec.Databases)
            if (!Has(r.Database, d)) return false;
        foreach (var v in spec.Versions)
            if (!Has(r.Version, v)) return false;
        foreach (var t in spec.Texts)
            if (!Has(text, t)) return false;
        return true;
    }

    /// <summary>Trecho do conteudo onde o termo aparece (uma linha), para o detalhe; vazio quando nao aparece.</summary>
    public static string Snippet(string? text, string term, int width = 160)
    {
        if (string.IsNullOrEmpty(text) || term.Length == 0) return "";
        var at = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return "";
        var start = text.LastIndexOf('\n', at) + 1;
        var end = text.IndexOf('\n', at);
        if (end < 0) end = text.Length;
        var line = text[start..end].Trim();
        return line.Length > width ? line[..width] + "…" : line;
    }

    public static string SearchHint => "Ex.: tabela:PEDIDO · situação:divergente · banco:AUTCOM · versão:48.2 · texto:DROP (Enter lê o conteúdo dos .sql)";

    // ------------------------------------------------------------ previa do .sql
    private static readonly Regex Verb = new(@"^\s*(ALTER|CREATE|DROP|INSERT|UPDATE|DELETE|TRUNCATE|DELIMITER|SELECT|SET|USE|REPLACE|CALL|GRANT)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static bool IsDestructive(string command) =>
        Regex.IsMatch(command, @"\b(DROP\s+(TABLE|COLUMN|DATABASE)|TRUNCATE|DELETE\s+FROM)\b", RegexOptions.IgnoreCase);

    /// <summary>Quebra o texto do .sql em blocos de comando (uma linha ';' fecha); comentarios soltos ficam de fora.</summary>
    public static List<string> Commands(string section)
    {
        var list = new List<string>();
        var sb = new StringBuilder();
        foreach (var raw in section.Replace("\r\n", "\n").Split('\n'))
        {
            var l = raw.TrimEnd();
            var t = l.TrimStart();
            if (sb.Length == 0 && (t.Length == 0 || t.StartsWith("--") || t.StartsWith('#'))) continue;
            sb.Append(l).Append("\r\n");
            if (t.EndsWith(';') || t.StartsWith("DELIMITER ;", StringComparison.OrdinalIgnoreCase))
            {
                list.Add(sb.ToString().TrimEnd());
                sb.Clear();
            }
        }
        if (sb.Length > 0) list.Add(sb.ToString().TrimEnd());
        return list;
    }

    public static List<PreviewSection> PreviewSections(string sql)
    {
        var sections = new List<(string Title, StringBuilder Body)>();
        foreach (var raw in sql.Replace("\r\n", "\n").Split('\n'))
        {
            if (raw.StartsWith("-- ====="))
            {
                sections.Add((raw.Trim('-', '=', ' '), new StringBuilder()));
                sections[^1].Body.Append(raw).Append("\r\n");
            }
            else if (sections.Count == 0) sections.Add(("Cabeçalho", new StringBuilder().Append(raw).Append("\r\n")));
            else sections[^1].Body.Append(raw).Append("\r\n");
        }
        return sections.Select(s =>
        {
            var cmds = Commands(s.Body.ToString());
            return new PreviewSection(s.Title, s.Body.ToString().TrimEnd(), cmds.Count, cmds.Count(IsDestructive));
        }).Where(s => s.Commands > 0 && s.Title != "Cabeçalho").ToList();
    }

    /// <summary>Quantos comandos de cada tipo (ALTER, INSERT, DROP...) o texto tem, do mais comum ao menos.</summary>
    public static List<(string Verb, int Count)> VerbCounts(string sql) =>
        PreviewSections(sql).SelectMany(s => Commands(s.Text))
            .Select(c => Verb.Match(c) is { Success: true } m ? m.Groups[1].Value.ToUpperInvariant() : "OUTROS")
            .Where(v => v != "DELIMITER")
            .GroupBy(v => v).Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).ThenBy(x => x.Key).ToList();

    public static string VerbText(IReadOnlyList<(string Verb, int Count)> counts) =>
        counts.Count == 0 ? "sem comandos" : string.Join(" · ", counts.Select(c => $"{c.Count:N0} {c.Verb}"));

    /// <summary>So os comandos destrutivos (DROP, TRUNCATE, DELETE) de cada trecho, para a previa filtrada.</summary>
    public static string OnlyDestructive(string sql)
    {
        var sb = new StringBuilder();
        foreach (var s in PreviewSections(sql))
        {
            var bad = Commands(s.Text).Where(IsDestructive).ToList();
            if (bad.Count == 0) continue;
            sb.Append("-- ===== ").Append(s.Title).Append(" =====\r\n");
            foreach (var c in bad) sb.Append(c).Append("\r\n");
            sb.Append("\r\n");
        }
        return sb.Length == 0 ? "-- Nenhum comando destrutivo (DROP, TRUNCATE, DELETE) neste .sql.\r\n" : sb.ToString();
    }

    /// <summary>Texto que a tabela mostra quando nao ha linha para exibir (diz o proximo passo).</summary>
    public static string EmptyText(bool scanned, int total, int shown, bool scanning)
    {
        if (scanning) return "Varrendo os scripts…";
        if (!scanned) return "Nenhum script ainda.\nMarque as versões em Configuração e clique em Varrer (F5).";
        if (total == 0) return "Nenhum .sql nas versões marcadas.\nConfira a pasta das versões e a subpasta dos scripts (padrão SCRIPTS).";
        return shown == 0 ? "Nenhum script bate com os filtros e a busca.\nClique em Limpar filtros ou apague a busca." : "";
    }

    // ------------------------------------------------------------ colunas
    public static readonly string[] OptionalColumns = { "Banco", "A rodar", "Tamanho", "Comandos" };
}
