using System.Text.Json;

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
}

public sealed class MonitorState
{
    /// <summary>Ultima revisao processada por pasta (URL).</summary>
    public Dictionary<string, long> LastRevision { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<WatchItem> Watch { get; set; } = [];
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
