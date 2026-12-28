using System.Text;

namespace MonitorSVN.Services;

public enum HashMatch { Empty, Partial, Match, Differs }

/// <summary>Uma secao do diagnostico: titulo e linhas (rotulo, valor).</summary>
public sealed record DiagSection(string Title, IReadOnlyList<(string Label, string Value)> Lines);

/// <summary>Regras de apresentacao da janela Sobre (so texto; nada e gravado).</summary>
public static class AboutInfo
{
    /// <summary>"AB12CD34 EF56…" em blocos de 8 caracteres, para ler e comparar.</summary>
    public static string GroupHash(string hash)
    {
        var h = (hash ?? "").Trim();
        if (h.Length == 0 || h.Contains(' ') || !h.All(Uri.IsHexDigit)) return h;
        var sb = new StringBuilder();
        for (var i = 0; i < h.Length; i += 8) { if (i > 0) sb.Append(' '); sb.Append(h, i, Math.Min(8, h.Length - i)); }
        return sb.ToString();
    }

    public static string NormalizeHash(string? text) => new string((text ?? "").Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();

    /// <summary>Compara o hash digitado (com espacos, hifens ou minusculas) com o do executavel.</summary>
    public static HashMatch CompareHash(string? expected, string? actual)
    {
        var e = NormalizeHash(expected);
        var a = NormalizeHash(actual);
        if (e.Length == 0) return HashMatch.Empty;
        if (a.Length == 0) return HashMatch.Differs;
        if (e == a) return HashMatch.Match;
        return e.Length < a.Length && a.StartsWith(e, StringComparison.Ordinal) ? HashMatch.Partial : HashMatch.Differs;
    }

    /// <summary>Corta no meio ("C:\Users\…\publish\MonitorSVN.exe"), mantendo o comeco e o fim, que sao o que importa num caminho.</summary>
    public static string MiddleTrim(string? text, int max)
    {
        var t = text ?? "";
        if (max < 5 || t.Length <= max) return t;
        var keepEnd = (max - 1) * 3 / 5;
        var keepStart = max - 1 - keepEnd;
        return t[..keepStart] + "…" + t[^keepEnd..];
    }

    public static string Uptime(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        if (span.TotalMinutes < 1) return "menos de 1 min";
        if (span.TotalHours < 1) return $"{(int)span.TotalMinutes} min";
        if (span.TotalDays < 1) return $"{(int)span.TotalHours} h {span.Minutes:00} min";
        return $"{(int)span.TotalDays} d {span.Hours} h";
    }

    public static string SizeText(long bytes) =>
        bytes < 1024 ? $"{bytes} B" : bytes < 1024 * 1024 ? $"{bytes / 1024.0:0.#} KB" : $"{bytes / 1024.0 / 1024:0.#} MB";

    /// <summary>Tema do atalho na tela Sobre.</summary>
    public static string GroupOf(string gesture) =>
        gesture.StartsWith("Ctrl+Shift", StringComparison.Ordinal) ? "Janelas"
        : gesture.Contains("Ctrl++", StringComparison.Ordinal) ? "Tamanho da interface"
        : gesture is "F1" or "Esc" ? "Geral"
        : "Monitor";

    public static readonly string[] GroupOrder = { "Monitor", "Janelas", "Tamanho da interface", "Geral" };

    /// <summary>Atalhos das outras janelas (a janela principal esta em <see cref="Shortcuts.Help"/>).</summary>
    public static readonly (string Window, string Gesture, string What)[] OtherWindows =
    [
        ("Consulta SVN", "Ctrl+L", "Foca a busca"),
        ("Consulta SVN", "Ctrl+F", "Filtra dentro do resultado"),
        ("Consulta SVN", "F5", "Consulta de novo"),
        ("Consulta SVN", "Esc", "Cancela a consulta ou fecha"),
        ("Resumo", "F5", "Atualiza"),
        ("Resumo", "Ctrl+E", "Exporta CSV"),
        ("Resumo", "Ctrl+F", "Procura autor"),
        ("Resumo", "Ctrl+C", "Copia o resumo"),
        ("Incluir / Remover lib", "F5", "Atualiza a prévia"),
        ("Incluir / Remover lib", "Ctrl+Enter", "Confirma"),
    ];

    /// <summary>Tira usuario e senha de uma URL (user:senha@host); texto que nao e URL volta como esta.</summary>
    public static string Redact(string? url)
    {
        var u = (url ?? "").Trim();
        if (u.Length == 0) return "—";
        return Uri.TryCreate(u, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.UserInfo)
            ? u.Replace(uri.UserInfo + "@", "", StringComparison.Ordinal) : u;
    }

    /// <summary>"existe · 12 arquivos · mais novo: monitor.log (28/12 11:20, 40 KB)" ou "não existe ainda".</summary>
    public static string FolderSummary(string? folder, string pattern = "*")
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return "não existe ainda";
        try
        {
            var files = new DirectoryInfo(folder).GetFiles(pattern, SearchOption.TopDirectoryOnly);
            if (files.Length == 0) return "existe · vazia";
            var newest = files.OrderByDescending(f => f.LastWriteTime).First();
            return $"existe · {files.Length:N0} arquivo{(files.Length == 1 ? "" : "s")} · mais novo: {newest.Name} ({newest.LastWriteTime:dd/MM HH:mm}, {SizeText(newest.Length)})";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "existe · sem permissão para listar"; }
    }

    /// <summary>Texto do diagnostico para mandar ao suporte.</summary>
    public static string DiagnosticText(IEnumerable<DiagSection> sections, string appVersion, string machine, DateTime now)
    {
        var sb = new StringBuilder();
        foreach (var s in sections)
        {
            sb.AppendLine($"[{s.Title}]");
            foreach (var (label, value) in s.Lines) sb.AppendLine($"{label}: {value}");
            sb.AppendLine();
        }
        sb.Append($"-- Monitor SVN v{appVersion} · {machine} · {now:dd/MM/yyyy HH:mm}");
        return sb.ToString();
    }
}
