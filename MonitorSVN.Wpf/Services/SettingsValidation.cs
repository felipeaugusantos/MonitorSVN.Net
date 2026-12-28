namespace MonitorSVN.Services;

/// <summary>Validacao leve dos campos da aba Configuracoes (so formato; nao acessa rede).</summary>
public static class SettingsValidation
{
    private static readonly string[] Schemes = ["http", "https", "svn", "svn+ssh", "file"];

    /// <summary>Mensagem de erro, ou null se vazio/valido.</summary>
    public static string? Url(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return null;
        if (Uri.TryCreate(t, UriKind.Absolute, out var u) && Schemes.Contains(u.Scheme, StringComparer.OrdinalIgnoreCase) &&
            (u.Scheme == "file" || u.Host.Length > 0)) return null;
        return "Endereço inválido. Use algo como https://servidor/caminho";
    }

    /// <summary>Minutos de 5 a 1440.</summary>
    public static string? Minutes(string? text)
    {
        var t = (text ?? "").Trim();
        return int.TryParse(t, out var n) && n is >= 5 and <= 1440 ? null : "Use de 5 a 1440 minutos.";
    }

    /// <summary>Porta de 1 a 65535.</summary>
    public static string? Port(string? text) =>
        int.TryParse((text ?? "").Trim(), out var n) && n is >= 1 and <= 65535 ? null : "Use uma porta de 1 a 65535.";

    /// <summary>Um ou mais e-mails separados por ponto e virgula (ou virgula). Vazio = valido (a janela exige so se o canal estiver ligado).</summary>
    public static string? EmailList(string? text)
    {
        var parts = (text ?? "").Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var p in parts)
        {
            var at = p.IndexOf('@');
            if (at < 1 || at != p.LastIndexOf('@') || at == p.Length - 1 || p.Contains(' ') || !p[(at + 1)..].Contains('.'))
                return $"E-mail inválido: {p}";
        }
        return null;
    }

    /// <summary>Endereco do webhook do Chat: precisa ser https://.</summary>
    public static string? Webhook(string? text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return null;
        return Uri.TryCreate(t, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.Host.Length > 0 ? null : "O endereço do webhook deve começar com https://";
    }
}
