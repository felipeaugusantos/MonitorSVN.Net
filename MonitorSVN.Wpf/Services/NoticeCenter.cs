using System.Text.Json;
using System.Text.RegularExpressions;

namespace MonitorSVN.Services;

public enum NoticeKind { Build, Ddl, Monitor, Fechamento }
public enum NoticeSeverity { Info, Warning, Error }

/// <summary>Um aviso que o app deu (balao, faixa, e-mail ou Chat), guardado para consulta depois.</summary>
public sealed class NoticeItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTime Time { get; set; }
    public NoticeKind Kind { get; set; }
    public NoticeSeverity Severity { get; set; }
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public bool Read { get; set; }

    public string KindText => Kind switch
    {
        NoticeKind.Build => "Build",
        NoticeKind.Ddl => "DDL",
        NoticeKind.Fechamento => "Fechamento",
        _ => "Monitor"
    };

    public string SeverityText => Severity switch { NoticeSeverity.Error => "Erro", NoticeSeverity.Warning => "Atenção", _ => "Info" };
    public string TimeText => Time.ToString("dd/MM HH:mm");

    private static readonly Regex ReqRx = new(@"\bREQ\s+(\d{3,})", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Numeros de req citados no aviso de DDL ("REQ 474378 saiu nas versoes..."), sem repetir.</summary>
    public IReadOnlyList<int> Reqs()
    {
        var found = new List<int>();
        foreach (Match m in ReqRx.Matches(Text))
            if (int.TryParse(m.Groups[1].Value, out var n) && !found.Contains(n)) found.Add(n);
        return found;
    }
}

/// <summary>
/// Central de avisos: historico persistente do que o app avisou, com lido/nao lido. Evita repetir o mesmo aviso
/// (mesmo tipo, titulo e texto) dentro de <see cref="DedupeWindow"/> e guarda so os mais recentes.
/// </summary>
public sealed class NoticeCenter
{
    public const int MaxItems = 300;
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);
    public static readonly TimeSpan DedupeWindow = TimeSpan.FromHours(6);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string? _path;
    private readonly object _gate = new();
    private readonly List<NoticeItem> _items = [];

    public NoticeCenter(string? path = null)
    {
        _path = path;
        if (path is not null) Load();
    }

    public event Action? Changed;

    public IReadOnlyList<NoticeItem> Items { get { lock (_gate) return _items.OrderByDescending(i => i.Time).ToList(); } }
    public int Unread { get { lock (_gate) return _items.Count(i => !i.Read); } }

    /// <summary>Pior gravidade entre os nao lidos (null = nenhum nao lido).</summary>
    public NoticeSeverity? WorstUnread { get { lock (_gate) return _items.Where(i => !i.Read).Select(i => (NoticeSeverity?)i.Severity).Max(); } }

    /// <summary>Registra o aviso. Devolve false se era repeticao recente (nao registra de novo).</summary>
    public bool Add(NoticeKind kind, NoticeSeverity severity, string title, string text, DateTime now)
    {
        lock (_gate)
        {
            if (_items.Any(i => i.Kind == kind && i.Title == title && i.Text == text && now - i.Time < DedupeWindow)) return false;
            _items.Add(new NoticeItem { Time = now, Kind = kind, Severity = severity, Title = title, Text = text });
            Trim(now);
        }
        Save();
        Changed?.Invoke();
        return true;
    }

    public void MarkRead(Guid id, bool read = true)
    {
        lock (_gate) { var i = _items.FirstOrDefault(x => x.Id == id); if (i is null) return; i.Read = read; }
        Save();
        Changed?.Invoke();
    }

    public void MarkAllRead()
    {
        lock (_gate) foreach (var i in _items) i.Read = true;
        Save();
        Changed?.Invoke();
    }

    public void Remove(Guid id)
    {
        lock (_gate) _items.RemoveAll(i => i.Id == id);
        Save();
        Changed?.Invoke();
    }

    /// <summary>Apaga os avisos ja lidos.</summary>
    public int ClearRead()
    {
        int n;
        lock (_gate) n = _items.RemoveAll(i => i.Read);
        Save();
        Changed?.Invoke();
        return n;
    }

    private void Trim(DateTime now)
    {
        _items.RemoveAll(i => now - i.Time > MaxAge);
        if (_items.Count > MaxItems)
        {
            var drop = _items.OrderBy(i => i.Time).Take(_items.Count - MaxItems).ToHashSet();
            _items.RemoveAll(drop.Contains);
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var list = JsonSerializer.Deserialize<List<NoticeItem>>(File.ReadAllText(_path), Json);
            if (list is not null) _items.AddRange(list);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            AppLog.Warn("Nao foi possivel ler o historico de avisos; recomecando vazio.", ex);
        }
    }

    private void Save()
    {
        if (_path is null) return;
        try
        {
            string json;
            lock (_gate) json = JsonSerializer.Serialize(_items, Json);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Nao foi possivel gravar o historico de avisos.", ex);
        }
    }
}
