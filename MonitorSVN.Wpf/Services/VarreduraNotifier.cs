using System.Text.Json;
using MonitorSVN.Models;

namespace MonitorSVN.Services;

/// <summary>
/// Avisa a Varredura (outro sistema, so leitura) que uma versao terminou de ser gerada.
/// Grava uma linha JSON por evento em "&lt;pasta raiz&gt;\_monitorsvn_eventos.jsonl".
/// O arquivo fica na RAIZ de proposito: a Varredura so trata subpastas como projetos,
/// entao ele nao interfere na varredura nem entra na pasta da versao.
/// Falha ao gravar nunca atrapalha o monitoramento.
/// </summary>
public static class VarreduraNotifier
{
    public const string FileName = "_monitorsvn_eventos.jsonl";

    private static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly object Gate = new();

    /// <summary>Eventos mais antigos que isso saem do arquivo ao abrir o app (o historico do Monitor tambem guarda 90 dias).</summary>
    public const int KeepDays = 90;

    /// <summary>Maximo de linhas esperando a pasta voltar (evita crescer sem limite se ela ficar fora do ar).</summary>
    public const int MaxPending = 500;

    public const string FromFile = "arquivo";
    public const string FromJenkins = "jenkins";

    // linhas que nao puderam ser gravadas, por arquivo: sao gravadas na proxima chamada (Notify ou Flush)
    private static readonly Dictionary<string, List<string>> Pending = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Failing = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="origem">De onde veio o resultado: <see cref="FromFile"/> (concluido.txt/erro.txt) ou <see cref="FromJenkins"/>.</param>
    public static void Notify(AppSettings settings, LogEntry entry, string origem = FromFile)
    {
        if (entry.Status is not (BuildStatus.Generated or BuildStatus.Error)) return;

        var evento = new
        {
            quando = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
            versao = entry.Version,
            revisao = entry.Revision,
            autor = entry.Author,
            commit_em = entry.Timestamp.ToString("yyyy-MM-ddTHH:mm:ss"),
            status = entry.Status == BuildStatus.Generated ? "gerado" : "erro",
            detalhe = entry.Status == BuildStatus.Error ? entry.ErrorDetail : null,
            origem
        };

        var path = Path.Combine(settings.GenerationRoot, FileName);
        lock (Gate)
        {
            if (!Pending.TryGetValue(path, out var queue)) Pending[path] = queue = new List<string>();
            if (queue.Count >= MaxPending) queue.RemoveAt(0);
            queue.Add(JsonSerializer.Serialize(evento, Json));
            WritePending(settings.GenerationRoot, path, queue);
        }
    }

    /// <summary>Tenta gravar os eventos que ficaram esperando (pasta de rede que voltou).</summary>
    public static void Flush(AppSettings settings)
    {
        var path = Path.Combine(settings.GenerationRoot, FileName);
        lock (Gate)
        {
            if (Pending.TryGetValue(path, out var queue) && queue.Count > 0)
                WritePending(settings.GenerationRoot, path, queue);
        }
    }

    /// <summary>Quantos eventos estao esperando para ser gravados neste arquivo.</summary>
    public static int PendingCount(AppSettings settings)
    {
        lock (Gate)
            return Pending.TryGetValue(Path.Combine(settings.GenerationRoot, FileName), out var q) ? q.Count : 0;
    }

    // chamada com Gate seguro: grava tudo ou deixa tudo na fila
    private static void WritePending(string root, string path, List<string> queue)
    {
        try
        {
            Directory.CreateDirectory(root);
            // FileShare.ReadWrite: a Varredura pode estar lendo ao mesmo tempo
            // uma unica escrita: se falhar, nada foi gravado pela metade e a fila segue inteira
            var bytes = new System.Text.UTF8Encoding(false).GetBytes(string.Concat(queue.Select(l => l + Environment.NewLine)));
            using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                stream.Write(bytes, 0, bytes.Length);
            var count = queue.Count;
            queue.Clear();
            if (Failing.Remove(path)) AppLog.Info($"Eventos da Varredura voltaram a ser gravados ({count} pendente(s) enviados).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // pasta de rede indisponivel etc.: o aviso e opcional, mas fica registrado e e tentado de novo
            if (Failing.Add(path))
                AppLog.Warn($"Nao foi possivel gravar o evento para a Varredura em {path}. Sera tentado de novo na proxima verificacao.", ex);
        }
    }

    /// <summary>
    /// Remove do arquivo os eventos com mais de <paramref name="keepDays"/> dias. Linhas que nao sao JSON valido ou
    /// sem "quando" ficam como estao. Se o arquivo estiver em uso, nada e feito (tenta na proxima abertura).
    /// </summary>
    /// <returns>Quantas linhas foram removidas.</returns>
    public static int Trim(AppSettings settings, DateTime? now = null, int keepDays = KeepDays)
    {
        var path = Path.Combine(settings.GenerationRoot, FileName);
        var cutoff = (now ?? DateTime.Now).AddDays(-keepDays);
        try
        {
            lock (Gate)
            {
                if (!File.Exists(path)) return 0;
                var lines = File.ReadAllLines(path);
                var kept = lines.Where(l => !IsOlderThan(l, cutoff)).ToList();
                if (kept.Count == lines.Length) return 0;

                var tmp = path + ".tmp";
                File.WriteAllLines(tmp, kept, new System.Text.UTF8Encoding(false));
                File.Move(tmp, path, overwrite: true);
                return lines.Length - kept.Count;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Nao foi possivel limpar os eventos antigos da Varredura.", ex);
            return 0;
        }
    }

    private static bool IsOlderThan(string line, DateTime cutoff)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.TryGetProperty("quando", out var q) &&
                   DateTime.TryParse(q.GetString(), System.Globalization.CultureInfo.InvariantCulture,
                       System.Globalization.DateTimeStyles.None, out var when) && when < cutoff;
        }
        catch (JsonException) { return false; }
    }
}
