using System.Text;
using MonitorSVN.Models;

namespace MonitorSVN.Services;

/// <summary>Um arquivo de um commit: a acao do SVN (A, M, D, R) e o caminho.</summary>
public sealed record FileChange(string Action, string Path)
{
    public string ActionText => Action switch { "A" => "Adicionado", "M" => "Modificado", "D" => "Apagado", "R" => "Substituído", _ => Action };

    /// <summary>Pasta do arquivo, para agrupar a lista.</summary>
    public string Folder => ConsultaView.FolderOf(Path);
}

/// <summary>Uma linha do "svn diff": o texto e que tipo de linha e (para colorir).</summary>
public enum DiffKind { Context, Add, Remove, Hunk, File, Meta }
public sealed record DiffLine(string Text, DiffKind Kind);

public sealed class DiffResult
{
    public IReadOnlyList<DiffLine> Lines { get; init; } = Array.Empty<DiffLine>();
    public int Files { get; init; }
    public int Added { get; init; }
    public int Removed { get; init; }
    public int TotalLines { get; init; }
    public bool Truncated => Lines.Count < TotalLines;
}

/// <summary>Um pedaco do grafico de atividade: um dia ou uma semana, e quantos commits cairam nele.</summary>
public sealed record ActivityBucket(DateTime Start, DateTime End, int Count)
{
    public string Label => Start == End ? Start.ToString("dd/MM/yyyy (ddd)") : $"{Start:dd/MM} a {End:dd/MM}";
}

/// <summary>Regras de apresentacao da Consulta SVN (so leitura e texto).</summary>
public static class SvnView
{
    /// <summary>Linhas "M /trunk/x.cs" do log viram acao + caminho.</summary>
    public static List<FileChange> ParseFiles(IReadOnlyList<string>? paths) =>
        (paths ?? Array.Empty<string>()).Select(p =>
        {
            var t = p.Trim();
            var i = t.IndexOf(' ');
            return i > 0 && i <= 2 ? new FileChange(t[..i], t[(i + 1)..].Trim()) : new FileChange("", t);
        }).ToList();

    /// <summary>Quantos arquivos por acao ("3 modificados, 1 adicionado"), na ordem A, M, D, R.</summary>
    public static string FilesSummary(IReadOnlyList<FileChange> files)
    {
        var parts = new List<string>();
        foreach (var (a, one, many) in new[] { ("A", "adicionado", "adicionados"), ("M", "modificado", "modificados"), ("D", "apagado", "apagados"), ("R", "substituído", "substituídos") })
        {
            var n = files.Count(f => f.Action == a);
            if (n > 0) parts.Add($"{n} {(n == 1 ? one : many)}");
        }
        return string.Join(", ", parts);
    }

    public static List<FileChange> FilterFiles(IEnumerable<FileChange> files, string? text)
    {
        var q = text?.Trim() ?? "";
        return files.Where(f => q.Length == 0 || f.Path.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>O commit tem o texto na mensagem, no autor, nas versoes ou em algum caminho? Texto vazio casa com todos.</summary>
    public static bool Matches(SvnCommitRow r, string? text)
    {
        var q = text?.Trim() ?? "";
        if (q.Length == 0) return true;
        return r.Message.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Author.Contains(q, StringComparison.OrdinalIgnoreCase) ||
               r.Versions.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Revision.ToString().Contains(q, StringComparison.Ordinal) ||
               (r.Paths ?? Array.Empty<string>()).Any(p => p.Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    public static List<(string Author, int Count)> AuthorCounts(IEnumerable<SvnCommitRow> rows) =>
        rows.GroupBy(r => r.Author, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.First().Author, g.Count())).OrderByDescending(x => x.Item2).ThenBy(x => x.Item1, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Commits por dia (ate 62 dias de intervalo) ou por semana (acima disso), do primeiro ao ultimo dia com commit; dias vazios entram com zero.</summary>
    public static List<ActivityBucket> Activity(IEnumerable<SvnCommitRow> rows)
    {
        var dates = rows.Select(r => r.Timestamp.Date).ToList();
        if (dates.Count == 0) return new();
        var min = dates.Min();
        var max = dates.Max();
        var span = (max - min).Days + 1;
        var step = span <= 62 ? 1 : 7;
        var result = new List<ActivityBucket>();
        for (var start = min; start <= max; start = start.AddDays(step))
        {
            var end = step == 1 ? start : start.AddDays(step - 1);
            result.Add(new ActivityBucket(start, end, dates.Count(d => d >= start && d <= end)));
        }
        return result;
    }

    /// <summary>Situacao do commit na lista principal do monitor: texto curto e tipo (err, progress, warn, ok, neutral, none).</summary>
    public static (string Text, string Kind) MonitorStatus(IEnumerable<LogEntry> entriesOfRevision)
    {
        var list = entriesOfRevision.ToList();
        if (list.Count == 0) return ("Fora do monitor", "none");
        (string Text, string Kind) main =
            list.Any(e => e.Status == BuildStatus.Error) ? ("Erro", "err")
            : list.Any(e => e.Status == BuildStatus.InProgress) ? ("Em andamento", "progress")
            : list.Any(e => e.Status == BuildStatus.Pending) ? ("Pendente", "warn")
            : list.Any(e => e.Status == BuildStatus.Generated) ? ("Gerado", "ok")
            : ("Ignorado", "neutral");
        return list.Any(e => e.HasPendingDdl) ? (main.Text + " · DDL!", main.Kind) : main;
    }

    /// <summary>Marca cada commit com a situacao dele no monitor (casando pela revisao).</summary>
    public static List<SvnCommitRow> WithMonitor(IEnumerable<SvnCommitRow> rows, IEnumerable<LogEntry>? monitor)
    {
        var byRevision = (monitor ?? Array.Empty<LogEntry>()).GroupBy(e => (e.Revision ?? "").Trim().TrimStart('r', 'R')).ToDictionary(g => g.Key, g => g.ToList());
        return rows.Select(r =>
        {
            var (text, kind) = MonitorStatus(byRevision.TryGetValue(r.Revision.ToString(), out var l) ? l : new());
            return r with { MonitorText = text, MonitorKind = kind };
        }).ToList();
    }

    /// <summary>Revisoes separadas por virgula e espaco, na ordem dada.</summary>
    public static string RevisionsText(IEnumerable<SvnCommitRow> rows) => string.Join(", ", rows.Select(r => r.Revision));

    /// <summary>Uma linha de resumo por commit, para colar em e-mail ou chat.</summary>
    public static string RowsText(IEnumerable<SvnCommitRow> rows) =>
        string.Join(Environment.NewLine, rows.Select(r => $"r{r.Revision} | {r.TimestampText} | {r.Author} | {(r.Versions.Length > 0 ? r.Versions : "sem versão")} | {r.MessageFirstLine}"));

    private static readonly string[] CsvHeader = { "Revisão", "Data", "Hora", "Autor", "Versão", "Mensagem", "Arquivos" };

    /// <summary>CSV (separador ";", como o do Resumo) dos commits dados; os arquivos vao numa celula so, separados por " | ".</summary>
    public static string ToCsv(IEnumerable<SvnCommitRow> rows)
    {
        var sb = new StringBuilder();
        sb.Append(string.Join(CsvExporter.Separator, CsvHeader)).Append("\r\n");
        foreach (var r in rows)
        {
            var fields = new[]
            {
                r.Revision.ToString(), r.Timestamp.ToString("dd/MM/yyyy"), r.Timestamp.ToString("HH:mm"), r.Author, r.Versions, r.Message,
                string.Join(" | ", r.Paths ?? Array.Empty<string>())
            };
            sb.Append(string.Join(CsvExporter.Separator, fields.Select(CsvField))).Append("\r\n");
        }
        return sb.ToString();
    }

    // mensagens de commit tem quebra de linha: o campo vai entre aspas para a linha do CSV nao se partir
    private static string CsvField(string v) =>
        v.Contains('\n') || v.Contains('\r') ? "\"" + v.Replace("\"", "\"\"") + "\"" : CsvExporter.Escape(v);

    /// <summary>Proximo limite de "Carregar mais": 200 → 500 → 1000; nulo quando ja esta no maximo.</summary>
    public static int? NextLimit(int current) => current < 500 ? 500 : current < 1000 ? 1000 : null;

    /// <summary>Le a saida do "svn diff": colore por tipo e conta arquivos, linhas acrescentadas e removidas. Passa de <paramref name="maxLines"/>: so as primeiras entram na lista (as contagens valem para tudo).</summary>
    public static DiffResult ParseDiff(string? diff, int maxLines = 4000)
    {
        var all = (diff ?? "").Replace("\r\n", "\n").Split('\n');
        if (all.Length > 0 && all[^1].Length == 0) all = all[..^1];
        int added = 0, removed = 0, files = 0;
        var lines = new List<DiffLine>();
        foreach (var raw in all)
        {
            var kind = raw.StartsWith("Index: ", StringComparison.Ordinal) ? DiffKind.File
                : raw.StartsWith("@@", StringComparison.Ordinal) ? DiffKind.Hunk
                : raw.StartsWith("+++ ", StringComparison.Ordinal) || raw.StartsWith("--- ", StringComparison.Ordinal) || raw.StartsWith("====", StringComparison.Ordinal) ? DiffKind.Meta
                : raw.StartsWith("Property changes on:", StringComparison.Ordinal) || raw.StartsWith("Modified: ", StringComparison.Ordinal) || raw.StartsWith("Added: ", StringComparison.Ordinal) ? DiffKind.Meta
                : raw.StartsWith('+') ? DiffKind.Add
                : raw.StartsWith('-') ? DiffKind.Remove
                : DiffKind.Context;
            if (kind == DiffKind.File) files++;
            else if (kind == DiffKind.Add) added++;
            else if (kind == DiffKind.Remove) removed++;
            if (lines.Count < maxLines) lines.Add(new DiffLine(raw, kind));
        }
        return new DiffResult { Lines = lines, Files = files, Added = added, Removed = removed, TotalLines = all.Length };
    }
}
