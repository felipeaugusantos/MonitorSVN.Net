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
}
