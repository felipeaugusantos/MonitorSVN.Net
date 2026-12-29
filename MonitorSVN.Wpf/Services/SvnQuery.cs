using System.Globalization;
using System.Xml.Linq;
using MonitorSVN.Models;

namespace MonitorSVN.Services;

/// <summary>Uma linha da tela Consulta SVN: um commit.</summary>
public sealed record SvnCommitRow(long Revision, DateTime Timestamp, string Author, string Versions, string Message, IReadOnlyList<string>? Paths = null)
{
    /// <summary>Situacao deste commit na lista principal do monitor (preenchida pela janela; vazia fora dela).</summary>
    public string MonitorText { get; init; } = "";

    /// <summary>Tipo da situacao: err, progress, warn, ok, neutral ou none (fora do monitor).</summary>
    public string MonitorKind { get; init; } = "";

    public string TimestampText => Timestamp.ToString("dd/MM/yyyy HH:mm");

    /// <summary>Quantos arquivos o commit alterou (coluna "Arq.").</summary>
    public int FileCount => Paths?.Count ?? 0;

    public bool IsToday => Timestamp.Date == DateTime.Today;

    /// <summary>Titulo do grupo quando a lista esta agrupada por dia.</summary>
    public string DayText => ConsultaView.DayLabel(Timestamp, DateTime.Today);

    /// <summary>Titulo do grupo quando a lista esta agrupada por versao (a primeira do commit).</summary>
    public string FirstVersion => VersionList.Count > 0 ? VersionList[0] : "Sem versão reconhecida";

    /// <summary>Data para a tabela: "hoje 14:32", "ontem 09:10" ou "23/12 14:32".</summary>
    public string WhenText => When(Timestamp, DateTime.Today);

    public static string When(DateTime time, DateTime today) =>
        time.Date == today.Date ? "hoje " + time.ToString("HH:mm")
        : time.Date == today.Date.AddDays(-1) ? "ontem " + time.ToString("HH:mm")
        : time.ToString("dd/MM HH:mm");

    /// <summary>Versoes reconhecidas do commit, uma a uma (a coluna Versao junta varias com virgula).</summary>
    public IReadOnlyList<string> VersionList => Versions.Split(", ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Um arquivo por linha, com a acao do SVN na frente (A, M, D); vazio se a consulta nao trouxe os caminhos.</summary>
    public string FilesText => Paths is { Count: > 0 } p ? string.Join(Environment.NewLine, p) : "";

    /// <summary>Primeira linha da mensagem (a celula e de uma linha so; a mensagem inteira vai no tooltip).</summary>
    public string MessageFirstLine
    {
        get
        {
            var line = Message.Split('\n', 2)[0].Trim();
            return line;
        }
    }
}

/// <summary>Resultado da consulta: as linhas e os diretorios que falharam (a consulta segue com os que responderam).</summary>
public sealed record SvnQueryResult(List<SvnCommitRow> Rows, List<string> Problems);

/// <summary>Consulta livre ao SVN pela tela Consulta SVN: por numero de revisao ou por texto, nos diretorios configurados.</summary>
public static class SvnQuery
{
    public const int DefaultLimit = 200;

    /// <summary>"507109" ou "r507109" (sem espacos extras) e uma revisao; qualquer outro texto e busca por texto.</summary>
    public static bool TryParseRevision(string? text, out long revision)
    {
        revision = 0;
        var t = (text ?? "").Trim();
        if (t.Length > 1 && (t[0] == 'r' || t[0] == 'R')) t = t[1..];
        return t.Length > 0 && t.All(char.IsDigit) && long.TryParse(t, out revision) && revision > 0;
    }

    /// <summary>
    /// Linhas de um "svn log -v --xml" (com mensagem). A versao vem da mesma regra do monitoramento; um commit que
    /// nao toca pasta de versao reconhecida (arquivo solto, copia) aparece com a coluna Versao vazia.
    /// </summary>
    public static List<SvnCommitRow> ParseRows(string xml, string repoPath)
    {
        var rows = new List<SvnCommitRow>();
        if (string.IsNullOrWhiteSpace(xml)) return rows;

        var versions = SvnLogParser.Parse(xml, repoPath, DateOnly.MinValue, DateOnly.MaxValue, Array.Empty<string>())
            .GroupBy(c => c.Revision)
            .ToDictionary(g => g.Key, g => string.Join(", ", g.Select(c => c.Version).Distinct()));

        foreach (var entry in XDocument.Parse(xml).Descendants("logentry"))
        {
            var revisionText = (string?)entry.Attribute("revision") ?? "";
            if (!long.TryParse(revisionText, out var revision)) continue;
            if (!DateTimeOffset.TryParse((string?)entry.Element("date"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var utc))
                continue;

            var paths = entry.Descendants("path")
                .Select(pe => (File: pe.Value.Trim(), Text: $"{(string?)pe.Attribute("action")} {pe.Value.Trim()}".Trim()))
                .Where(t => t.File.Length > 0).OrderBy(t => t.File, StringComparer.OrdinalIgnoreCase).Select(t => t.Text).ToList();
            rows.Add(new SvnCommitRow(
                revision, utc.LocalDateTime, (string?)entry.Element("author") ?? "",
                versions.TryGetValue(revisionText, out var v) ? v : "",
                ((string?)entry.Element("msg") ?? "").Trim(), paths));
        }
        return rows;
    }

    /// <summary>Junta as consultas de varios diretorios: o mesmo commit (mesma revisao) vira uma linha so; do mais novo ao mais antigo.</summary>
    public static List<SvnCommitRow> Merge(IEnumerable<IEnumerable<SvnCommitRow>> perDirectory, int limit) =>
        perDirectory.SelectMany(r => r)
            .GroupBy(r => r.Revision)
            .Select(g => g.Count() == 1 ? g.First() : g.First() with
            {
                Versions = string.Join(", ", g.SelectMany(r => r.Versions.Split(", ", StringSplitOptions.RemoveEmptyEntries))
                    .Distinct().OrderBy(v => v, StringComparer.Ordinal)),
                Paths = g.SelectMany(r => r.Paths ?? []).Distinct().OrderBy(t => t.Split(' ', 2)[^1], StringComparer.OrdinalIgnoreCase).ToList()
            })
            .OrderByDescending(r => r.Revision)
            .Take(limit)
            .ToList();

    /// <summary>Quantos commits cada versao tem no resultado, do mais frequente ao menos (para os chips de filtro).</summary>
    public static List<(string Version, int Count)> VersionCounts(IEnumerable<SvnCommitRow> rows) =>
        rows.SelectMany(r => r.VersionList).GroupBy(v => v)
            .Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).ThenBy(x => x.Key, StringComparer.Ordinal).ToList();

    /// <param name="text">Numero da revisao ("507109", "r507109") ou texto a procurar; vazio = os commits mais novos.</param>
    /// <param name="days">Quantos dias para tras (so na busca por texto ou na lista dos mais novos).</param>
    /// <param name="onlyDirectories">So estes diretorios (como estao nas configuracoes); nulo = todos.</param>
    /// <param name="from">Primeiro dia (substitui "dias para tras"); <paramref name="until"/> = ultimo dia (nulo = ate agora).</param>
    public static async Task<SvnQueryResult> RunAsync(SvnClient svn, AppSettings settings, string? text, int days,
        int limit, CancellationToken ct, IReadOnlyCollection<string>? onlyDirectories = null, DateOnly? from = null, DateOnly? until = null,
        long? revisionFrom = null, long? revisionTo = null, IProgress<(int Done, int Total, string Dir)>? progress = null)
    {
        var chosen = onlyDirectories is null ? settings.Directories : settings.Directories.Where(onlyDirectories.Contains).ToList();
        var dirs = chosen.Select(d => SvnLogParser.NormalizeDir(d, settings.SvnUrl)).Distinct().ToList();
        if (dirs.Count == 0) throw new InvalidOperationException("Nenhum diretório configurado para consultar.");
        if (string.IsNullOrWhiteSpace(settings.SvnUrl)) throw new InvalidOperationException("Informe a URL do SVN.");

        // faixa de revisoes (rev:510000-510500) ou uma revisao so (numero no campo); o texto, se houver, vira --search
        long? revision = revisionFrom ?? (TryParseRevision(text, out var r) ? r : null);
        string? search = revisionFrom is not null ? text : (revision is null ? text : null);
        var since = from ?? DateOnly.FromDateTime(DateTime.Now).AddDays(-Math.Max(1, days));
        var perDir = new List<List<SvnCommitRow>>();
        var problems = new List<string>();

        var index = 0;
        foreach (var dir in dirs)
        {
            progress?.Report((++index, dirs.Count, dir));
            try
            {
                var xml = await svn.QueryLogAsync(settings.SvnUrl, dir, revision, search, since, limit, ct, until, revisionTo);
                string repoPath;
                try { repoPath = await svn.RepoPathAsync(settings.SvnUrl, dir, ct); }
                catch (InvalidOperationException) { repoPath = dir; }
                perDir.Add(ParseRows(xml, repoPath));
            }
            catch (InvalidOperationException ex) when (!ct.IsCancellationRequested)
            {
                problems.Add($"{dir}: {ex.Message}");
            }
        }

        // revisao que nao existe em nenhum diretorio e erro em todos: sem linhas, os problemas explicam
        return new SvnQueryResult(Merge(perDir, limit), problems);
    }
}
