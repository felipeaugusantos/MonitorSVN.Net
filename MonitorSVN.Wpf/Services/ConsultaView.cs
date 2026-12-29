using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MonitorSVN.Services;

/// <summary>Uma parte "chave:valor" da busca; <see cref="Raw"/> e como foi digitada (para remover do campo).</summary>
public sealed record SearchToken(string Raw, string Label);

/// <summary>
/// O que o campo de busca da Consulta SVN entendeu: texto livre e operadores
/// (autor:, versao:, arquivo:, msg:, rev:510000-510500). So le texto; nada e gravado.
/// </summary>
public sealed record SearchSpec(string Free, string? Author, string? Version, string? File, string? Message, long? RevFrom, long? RevTo,
    IReadOnlyList<SearchToken> Tokens)
{
    public bool HasOperators => Tokens.Count > 0;

    /// <summary>Texto que vai ao "svn log --search": o livre; sem ele, o autor, a mensagem ou o arquivo. Versao e revisao nao vao.</summary>
    public string? ServerText =>
        Free.Length > 0 ? Free : Author ?? Message ?? File;

    public bool IsRange => RevFrom is not null;

    public static readonly SearchSpec Empty = new("", null, null, null, null, null, null, Array.Empty<SearchToken>());

    private static readonly Dictionary<string, string> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["autor"] = "autor", ["author"] = "autor",
        ["versao"] = "versao", ["versão"] = "versao", ["version"] = "versao", ["v"] = "versao",
        ["arquivo"] = "arquivo", ["file"] = "arquivo", ["arq"] = "arquivo",
        ["msg"] = "msg", ["mensagem"] = "msg",
        ["rev"] = "rev", ["revisao"] = "rev", ["revisão"] = "rev",
    };

    public static SearchSpec Parse(string? text)
    {
        string? author = null, version = null, file = null, msg = null;
        long? from = null, to = null;
        var free = new List<string>();
        var tokens = new List<SearchToken>();
        foreach (var raw in Split(text ?? ""))
        {
            var colon = raw.IndexOf(':');
            if (colon > 0 && Keys.TryGetValue(raw[..colon], out var key))
            {
                var value = raw[(colon + 1)..].Trim().Trim('"');
                if (value.Length > 0)
                {
                    switch (key)
                    {
                        case "autor": author = value; tokens.Add(new(raw, "autor: " + value)); continue;
                        case "versao": version = value; tokens.Add(new(raw, "versão: " + value)); continue;
                        case "arquivo": file = value; tokens.Add(new(raw, "arquivo: " + value)); continue;
                        case "msg": msg = value; tokens.Add(new(raw, "mensagem: " + value)); continue;
                        case "rev" when TryRange(value, out var a, out var b):
                            from = a; to = b;
                            tokens.Add(new(raw, a == b ? $"revisão: {a}" : $"revisões: {a} a {b}"));
                            continue;
                    }
                }
            }
            free.Add(raw.Trim('"'));
        }
        return new SearchSpec(string.Join(' ', free.Where(f => f.Length > 0)), author, version, file, msg, from, to, tokens);
    }

    /// <summary>Quebra por espacos, mantendo juntas as aspas ("duas palavras", msg:"duas palavras").</summary>
    private static IEnumerable<string> Split(string text)
    {
        var sb = new StringBuilder();
        var quoted = false;
        foreach (var c in text)
        {
            if (c == '"') { quoted = !quoted; sb.Append(c); }
            else if (char.IsWhiteSpace(c) && !quoted) { if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); } }
            else sb.Append(c);
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    private static bool TryRange(string value, out long from, out long to)
    {
        from = to = 0;
        var v = value.Trim().TrimStart('r', 'R');
        var parts = v.Split('-', StringSplitOptions.TrimEntries);
        static bool Num(string s, out long n) => long.TryParse(s.TrimStart('r', 'R'), out n) && n > 0;
        if (parts.Length == 1 && Num(parts[0], out from)) { to = from; return true; }
        if (parts.Length == 2 && Num(parts[0], out from) && Num(parts[1], out to)) { if (from > to) (from, to) = (to, from); return true; }
        return false;
    }

    /// <summary>O campo sem o operador <paramref name="token"/> (espacos arrumados).</summary>
    public static string Without(string? text, SearchToken token)
    {
        var t = text ?? "";
        var i = t.IndexOf(token.Raw, StringComparison.Ordinal);
        if (i >= 0) t = t.Remove(i, token.Raw.Length);
        return string.Join(' ', t.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>O campo com o operador <paramref name="key"/> trocado (ou acrescentado); valor vazio remove.</summary>
    public static string With(string? text, string key, string? value)
    {
        var spec = Parse(text);
        var tok = spec.Tokens.FirstOrDefault(t => t.Raw.StartsWith(key + ":", StringComparison.OrdinalIgnoreCase));
        var t0 = tok is null ? (text ?? "").Trim() : Without(text, tok);
        if (string.IsNullOrWhiteSpace(value)) return t0;
        var v = value.Contains(' ') ? $"\"{value}\"" : value;
        return (t0 + " " + key + ":" + v).Trim();
    }
}

public sealed record StatusCount(string Kind, string Label, int Count);
public sealed record Highlight(string Text, string Type, string Value);

/// <summary>Preferencias da Consulta SVN: o usuario do SVN de quem usa ("Meus commits") e as buscas favoritas.</summary>
public sealed class ConsultaPrefs
{
    public string Me { get; set; } = "";
    public List<string> Favorites { get; set; } = new();
}

/// <summary>Regras de apresentacao da Consulta SVN que nao dependem da tela.</summary>
public static class ConsultaView
{
    public const string PrefsFile = "consulta-svn.json";
    public const int MaxFavorites = 12;

    // ------------------------------------------------------------ filtro local pelos operadores

    /// <summary>O commit passa nos operadores da busca (autor, versao, arquivo, mensagem e faixa de revisao)? Texto livre nao entra: o SVN ja filtrou.</summary>
    public static bool Matches(SvnCommitRow r, SearchSpec spec)
    {
        if (spec.Author is { } a && !r.Author.Contains(a, StringComparison.OrdinalIgnoreCase)) return false;
        if (spec.Version is { } v && !r.Versions.Contains(v, StringComparison.OrdinalIgnoreCase)) return false;
        if (spec.Message is { } m && !r.Message.Contains(m, StringComparison.OrdinalIgnoreCase)) return false;
        if (spec.File is { } f && !(r.Paths ?? Array.Empty<string>()).Any(p => p.Contains(f, StringComparison.OrdinalIgnoreCase))) return false;
        if (spec.RevFrom is { } from && (r.Revision < from || r.Revision > (spec.RevTo ?? from))) return false;
        return true;
    }

    // ------------------------------------------------------------ situacao no monitor

    private static readonly (string Kind, string Label)[] KindOrder =
    {
        ("err", "Com erro"), ("progress", "Em andamento"), ("warn", "Pendente"), ("ok", "Gerado"), ("neutral", "Ignorado"), ("none", "Fora do monitor"),
    };

    public static string KindLabel(string? kind) => KindOrder.FirstOrDefault(k => k.Kind == kind).Label ?? "";

    /// <summary>Quantos commits em cada situacao do monitor (so as que existem); vazio quando a janela nao tem a lista do monitor.</summary>
    public static List<StatusCount> StatusCounts(IEnumerable<SvnCommitRow> rows)
    {
        var list = rows.ToList();
        return KindOrder.Select(k => new StatusCount(k.Kind, k.Label, list.Count(r => r.MonitorKind == k.Kind))).Where(c => c.Count > 0).ToList();
    }

    // ------------------------------------------------------------ frase-resumo e pontos de atencao

    private static string Plural(int n, string one, string many) => $"{n:N0} {(n == 1 ? one : many)}";

    public static string Headline(IReadOnlyCollection<SvnCommitRow> rows)
    {
        if (rows.Count == 0) return "";
        var authors = rows.Select(r => r.Author).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var versions = rows.SelectMany(r => r.VersionList).Distinct().Count();
        var min = rows.Min(r => r.Timestamp).Date;
        var max = rows.Max(r => r.Timestamp).Date;
        var sb = new StringBuilder();
        sb.Append(Plural(rows.Count, "commit", "commits")).Append(" de ").Append(Plural(authors, "autor", "autores"));
        if (versions > 0) sb.Append(" em ").Append(Plural(versions, "versão", "versões"));
        sb.Append(min == max ? $", em {min:dd/MM}" : $", de {min:dd/MM} a {max:dd/MM}");
        var hasMonitor = rows.Any(r => r.MonitorKind.Length > 0);
        if (hasMonitor)
        {
            var err = rows.Count(r => r.MonitorKind == "err");
            var outside = rows.Count(r => r.MonitorKind == "none");
            if (err > 0) sb.Append($" · {err:N0} com erro no monitor");
            if (outside > 0) sb.Append($" · {outside:N0} fora do monitor");
        }
        return sb.ToString();
    }

    /// <summary>Pontos de atencao clicaveis: autor mais ativo, versao mais tocada, erros e commits fora do monitor.</summary>
    public static List<Highlight> Highlights(IReadOnlyCollection<SvnCommitRow> rows)
    {
        var list = new List<Highlight>();
        if (rows.Count == 0) return list;
        var authors = SvnView.AuthorCounts(rows);
        if (authors.Count > 1) list.Add(new($"Mais ativo: {authors[0].Author} ({authors[0].Count})", "author", authors[0].Author));
        var versions = SvnQuery.VersionCounts(rows);
        if (versions.Count > 1 || (versions.Count == 1 && rows.Count > 1))
            list.Add(new($"Versão mais tocada: {versions[0].Version} ({versions[0].Count})", "version", versions[0].Version));
        var err = rows.Count(r => r.MonitorKind == "err");
        if (err > 0) list.Add(new($"{Plural(err, "commit com erro", "commits com erro")} no monitor", "kind", "err"));
        var outside = rows.Count(r => r.MonitorKind == "none");
        if (outside > 0) list.Add(new($"{outside:N0} fora do monitor", "kind", "none"));
        return list;
    }

    // ------------------------------------------------------------ lista, agrupamento e navegacao

    public static string DayLabel(DateTime time, DateTime today) =>
        time.Date == today.Date ? $"Hoje · {time:dd/MM/yyyy}"
        : time.Date == today.Date.AddDays(-1) ? $"Ontem · {time:dd/MM/yyyy}"
        : time.ToString("dd/MM/yyyy (ddd)", CultureInfo.GetCultureInfo("pt-BR"));

    /// <summary>O commit anterior (<paramref name="older"/>) ou o proximo da mesma versao: o de revisao mais proxima que divide alguma versao com o atual.</summary>
    public static SvnCommitRow? Neighbor(IEnumerable<SvnCommitRow> rows, SvnCommitRow current, bool older)
    {
        var mine = current.VersionList;
        if (mine.Count == 0) return null;
        var same = rows.Where(r => r.Revision != current.Revision && r.VersionList.Any(mine.Contains));
        return older
            ? same.Where(r => r.Revision < current.Revision).OrderByDescending(r => r.Revision).FirstOrDefault()
            : same.Where(r => r.Revision > current.Revision).OrderBy(r => r.Revision).FirstOrDefault();
    }

    /// <summary>"r514471 · 379.48.2.30.74.150.100.C · felipe.santos · 29/12 08:15 · mensagem": uma linha para colar no chat.</summary>
    public static string ChatLine(SvnCommitRow r) =>
        $"r{r.Revision} · {(r.Versions.Length > 0 ? r.Versions : "sem versão")} · {r.Author} · {r.Timestamp:dd/MM HH:mm} · {r.MessageFirstLine}";

    public static string ChatText(IEnumerable<SvnCommitRow> rows) => string.Join(Environment.NewLine, rows.Select(ChatLine));

    /// <summary>"Arquivos agrupados": a pasta do arquivo ("/Padrao/x/a.dpk" vira "/Padrao/x"); sem pasta, "(raiz)".</summary>
    public static string FolderOf(string path)
    {
        var p = (path ?? "").Trim().Replace('\\', '/');
        var i = p.LastIndexOf('/');
        return i > 0 ? p[..i] : "(raiz)";
    }

    /// <summary>URL de um caminho do log ("/Padrao/a b.dpk") sob a URL base, com cada trecho codificado.</summary>
    public static string RepoUrl(string baseUrl, string path) =>
        baseUrl.Trim().TrimEnd('/') + "/" + string.Join("/", (path ?? "").Trim().Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));

    public static string NowText(int index, int total, string dir, int seconds) =>
        $"Consultando {index} de {total} ({dir.Trim('/').Split('/').Last()})… {seconds} s";

    // ------------------------------------------------------------ preferencias (usuario e favoritos)

    public static ConsultaPrefs LoadPrefs(string? folder)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(folder)) return new();
            var path = Path.Combine(folder, PrefsFile);
            if (!File.Exists(path)) return new();
            return JsonSerializer.Deserialize<ConsultaPrefs>(File.ReadAllText(path)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    /// <summary>Grava as preferencias (so este arquivo, na pasta de dados do app). Devolve false se nao conseguiu.</summary>
    public static bool SavePrefs(string? folder, ConsultaPrefs prefs)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(folder)) return false;
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, PrefsFile);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(prefs, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Acrescenta (ou sobe para o topo) um favorito; sem repeticao, no maximo <see cref="MaxFavorites"/>.</summary>
    public static void AddFavorite(ConsultaPrefs prefs, string text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return;
        prefs.Favorites.RemoveAll(f => string.Equals(f, t, StringComparison.OrdinalIgnoreCase));
        prefs.Favorites.Insert(0, t);
        if (prefs.Favorites.Count > MaxFavorites) prefs.Favorites.RemoveRange(MaxFavorites, prefs.Favorites.Count - MaxFavorites);
    }
}
