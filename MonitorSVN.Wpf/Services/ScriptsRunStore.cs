using System.IO;
using System.Text;
using System.Text.Json;

namespace MonitorSVN.Services;

/// <summary>Um script que o usuario marcou como rodado num banco (so um registro do app: nada e executado ou alterado no banco).</summary>
public sealed record RunEntry(string Server, string Database, string Name, long Size, DateTime At);

/// <summary>
/// Lembra, neste computador, quais scripts ja foram rodados em cada banco (servidor + banco + nome + tamanho). Serve para os
/// comandos que nao da para conferir pela estrutura (INSERT, UPDATE...): marcado como rodado, o script sai das proximas varreduras.
/// </summary>
public sealed class ScriptsRunStore
{
    public const string FileName = "scripts_rodados.json";
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _path;
    private readonly List<RunEntry> _entries;

    public ScriptsRunStore(string folder)
    {
        _path = Path.Combine(folder, FileName);
        _entries = Load();
    }

    public IReadOnlyList<RunEntry> Entries => _entries;

    private static string Key(string server, string database, string name, long size) =>
        $"{server.Trim().ToLowerInvariant()}|{database.Trim().ToLowerInvariant()}|{name.ToLowerInvariant()}|{size}";

    private static string Key(RunEntry e) => Key(e.Server, e.Database, e.Name, e.Size);

    private List<RunEntry> Load()
    {
        try
        {
            return File.Exists(_path)
                ? JsonSerializer.Deserialize<List<RunEntry>>(File.ReadAllText(_path)) ?? new()
                : new();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Nao foi possivel ler {_path}.", ex);
            return new();
        }
    }

    private void Save()
    {
        var tmp = _path + ".tmp";
        File.WriteAllBytes(tmp, new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(_entries, Json)));
        File.Move(tmp, _path, overwrite: true);
    }

    public RunEntry? Find(string server, string database, string name, long size)
    {
        var k = Key(server, database, name, size);
        return _entries.FirstOrDefault(e => Key(e) == k);
    }

    /// <summary>Marca os scripts como rodados no banco. Quem ja estava marcado e mantido.</summary>
    public void Mark(string server, string database, IEnumerable<ScriptRow> rows, DateTime now)
    {
        foreach (var r in rows)
            if (Find(server, database, r.Name, r.Size) is null)
                _entries.Add(new RunEntry(server.Trim(), database.Trim(), r.Name, r.Size, now));
        Save();
    }

    public void Unmark(string server, string database, ScriptRow row)
    {
        var k = Key(server, database, row.Name, row.Size);
        _entries.RemoveAll(e => Key(e) == k);
        Save();
    }

    /// <summary>Aplica as marcas as linhas: o que ja foi rodado neste banco deixa de entrar no .sql.</summary>
    public void Apply(string server, string database, IEnumerable<ScriptRow> rows)
    {
        foreach (var r in rows)
        {
            var e = r.Duplicate ? null : Find(server, database, r.Name, r.Size);
            r.RunMark = e;
        }
    }
}
