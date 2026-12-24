using System.Text.Json;
using System.Text.Json.Serialization;

namespace DdlMonitor.State;

/// <summary>Um req visto numa pasta de versao e ainda em acompanhamento (script pendente ou sem script).</summary>
public sealed class WatchItem
{
    public int Req { get; set; }
    public string Folder { get; set; } = "";
    public long Revision { get; set; }
    public string Author { get; set; } = "";
    public DateTimeOffset Date { get; set; }
    /// <summary>Resumo do que ja foi avisado. Mesmo resumo = nada de novo = nao avisa de novo.</summary>
    public string? Signature { get; set; }
    /// <summary>Varreduras seguidas em que a fonte do script (Diario) falhou para este req.</summary>
    public int FailCount { get; set; }

    private const string PendingMark = "=Pending";

    /// <summary>O ultimo resultado conferido tinha objeto pendente (a assinatura e "banco|Tipo:Nome=Situacao;...").</summary>
    [JsonIgnore]
    public bool HasPending => Signature?.Contains(PendingMark, StringComparison.Ordinal) == true;

    /// <summary>Banco modelo do ultimo resultado conferido (vazio se a assinatura nao e de conferencia).</summary>
    [JsonIgnore]
    public string PendingDatabase => Signature is { } s && s.IndexOf('|') is var i and > 0 && HasPending ? s[..i] : "";

    /// <summary>Nomes dos objetos pendentes do ultimo resultado (ex.: "SUBREL.REL_NOVTEL").</summary>
    [JsonIgnore]
    public List<string> PendingObjects => !HasPending || Signature is null ? [] :
        Signature[(Signature.IndexOf('|') + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p.EndsWith(PendingMark, StringComparison.Ordinal))
            .Select(p => p[..^PendingMark.Length]).Select(p => p[(p.IndexOf(':') + 1)..]).ToList();
}

/// <summary>Req que tinha script pendente e passou a estar aplicado: historico para acompanhar o que ja foi rodado.</summary>
public sealed class AppliedItem
{
    public int Req { get; set; }
    public string Folder { get; set; } = "";
    public long Revision { get; set; }
    public string Author { get; set; } = "";
    public string Database { get; set; } = "";
    public List<string> Objects { get; set; } = [];
    /// <summary>Quando o monitor percebeu que ja estava aplicado.</summary>
    public DateTimeOffset AppliedAt { get; set; }
}

/// <summary>Req (e, opcionalmente, uma pasta de versao) que o usuario mandou ignorar: nao e conferido nem avisado.</summary>
public sealed class IgnoreRule
{
    public int Req { get; set; }
    /// <summary>Nome da pasta de versao (ex.: 379.48.2.40.5). Nulo = todas as pastas.</summary>
    public string? Folder { get; set; }
    public string Note { get; set; } = "";
    public DateTimeOffset Date { get; set; }
}

public sealed class MonitorState
{
    /// <summary>Req/pastas ignorados de proposito (falso alerta, req que nao vale para aquela versao).</summary>
    public List<IgnoreRule> Ignored { get; set; } = [];

    /// <summary>"svn://h/x/379.48.2.40.5/" -> "379.48.2.40.5"; vazio ou "todas" -> null.</summary>
    public static string? FolderKey(string? urlOrName)
    {
        if (string.IsNullOrWhiteSpace(urlOrName)) return null;
        var last = urlOrName.Trim().TrimEnd('/', '\\').Split('/', '\\').Last();
        return last.Equals("todas", StringComparison.OrdinalIgnoreCase) || last.Equals("todas as pastas", StringComparison.OrdinalIgnoreCase) ? null : last;
    }

    public bool IsIgnored(int req, string folderUrlOrName)
    {
        var f = FolderKey(folderUrlOrName);
        return Ignored.Any(r => r.Req == req && (r.Folder is null || string.Equals(r.Folder, f, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Regra que ignora o req/pasta (null se nao ha). Serve para dizer o motivo na explicacao.</summary>
    public IgnoreRule? FindRule(int req, string folderUrlOrName)
    {
        var f = FolderKey(folderUrlOrName);
        return Ignored.FirstOrDefault(r => r.Req == req && (r.Folder is null || string.Equals(r.Folder, f, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Passa a ignorar. Repetir o mesmo req/pasta so atualiza o motivo. Tira o req/pasta do acompanhamento.</summary>
    public void Ignore(int req, string? folder, string note, DateTimeOffset at)
    {
        var key = FolderKey(folder);
        Ignored.RemoveAll(r => r.Req == req && string.Equals(r.Folder, key, StringComparison.OrdinalIgnoreCase));
        Ignored.Add(new IgnoreRule { Req = req, Folder = key, Note = note.Trim(), Date = at });
        Watch.RemoveAll(w => IsIgnored(w.Req, w.Folder));
    }

    /// <summary>Remove a regra exata (mesmo req e mesma pasta; sem pasta = a regra de todas). Devolve quantas removeu.</summary>
    public int Unignore(int req, string? folder)
    {
        var key = FolderKey(folder);
        return Ignored.RemoveAll(r => r.Req == req && string.Equals(r.Folder, key, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Ultima revisao processada por pasta (URL).</summary>
    public Dictionary<string, long> LastRevision { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<WatchItem> Watch { get; set; } = [];

    /// <summary>Pendencias que passaram a aplicadas (mais recentes por ultimo); guarda so os ultimos dias.</summary>
    public List<AppliedItem> Applied { get; set; } = [];

    public void RecordApplied(WatchItem w, string previousSignature, DateTimeOffset at, int keepDays = 90)
    {
        var prev = new WatchItem { Signature = previousSignature };
        Applied.RemoveAll(a => a.Req == w.Req && string.Equals(a.Folder, w.Folder, StringComparison.OrdinalIgnoreCase));
        Applied.Add(new AppliedItem
        {
            Req = w.Req, Folder = w.Folder, Revision = w.Revision, Author = w.Author,
            Database = prev.PendingDatabase, Objects = prev.PendingObjects, AppliedAt = at
        });
        Applied.RemoveAll(a => at - a.AppliedAt > TimeSpan.FromDays(keepDays));
    }
}

public sealed class StateException(string message, Exception? inner = null) : Exception(message, inner);

public interface IStateStore
{
    MonitorState Load();
    void Save(MonitorState state);
}

public sealed class JsonStateStore(string path) : IStateStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public MonitorState Load()
    {
        if (!File.Exists(path)) return new MonitorState();
        try
        {
            var s = JsonSerializer.Deserialize<MonitorState>(File.ReadAllText(path), Json) ?? new MonitorState();
            s.LastRevision = new Dictionary<string, long>(s.LastRevision, StringComparer.OrdinalIgnoreCase);
            return s;
        }
        catch (JsonException ex)
        {
            // Nao recomecar do zero em silencio: reavisaria tudo. O usuario decide (corrigir ou apagar o arquivo).
            throw new StateException($"{path} esta corrompido ({ex.Message}). Corrija ou apague o arquivo para recomecar.", ex);
        }
    }

    public void Save(MonitorState state)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(state, Json));
        File.Move(tmp, path, overwrite: true);
    }
}
