namespace MonitorSVN.Services;

/// <summary>
/// Regras para "ignorar copia": cada uma e um trecho do nome da versao com um rotulo, escritas como "74.150.100 = Mazza".
/// O trecho casa por partes inteiras do nome, sem importar zeros a esquerda (40.05 casa com 379.48.2.40.5). Servem so para
/// avisar na janela Copiar; nada e bloqueado.
/// </summary>
public static class CopyIgnore
{
    public sealed record Rule(string Pattern, string Label);

    public static Rule? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var i = text.IndexOf('=');
        var pattern = (i < 0 ? text : text[..i]).Trim();
        var label = i < 0 ? "" : text[(i + 1)..].Trim();
        return Parts(pattern) is null ? null : new Rule(pattern, label);
    }

    /// <summary>Texto da regra pronto para a lista: "74.150.100 = Mazza", ou so o trecho quando nao ha rotulo.</summary>
    public static string Format(Rule r) => r.Label.Length == 0 ? r.Pattern : $"{r.Pattern} = {r.Label}";

    private static string[]? Parts(string text)
    {
        var parts = text.Trim().Split('.');
        return parts.Length > 0 && parts.All(p => p.Length > 0 && p.All(c => c is >= '0' and <= '9'))
            ? parts.Select(p => p.TrimStart('0') is { Length: > 0 } t ? t : "0").ToArray()
            : null;
    }

    private static string StripSuffix(string name)
    {
        foreach (var s in new[] { "_CLOUD", "_LOCAL" })
            if (name.EndsWith(s, StringComparison.OrdinalIgnoreCase)) return name[..^s.Length];
        return name;
    }

    /// <summary>Primeira regra que casa com o nome da pasta da versao, ou null.</summary>
    public static Rule? Match(string folderName, IEnumerable<string> rules)
    {
        var name = Parts(StripSuffix(folderName.Trim()));
        if (name is null) return null;
        foreach (var text in rules)
        {
            if (Parse(text) is not { } rule) continue;
            var p = Parts(rule.Pattern)!;
            for (var start = 0; start + p.Length <= name.Length; start++)
                if (p.Where((x, k) => name[start + k] == x).Count() == p.Length) return rule;
        }
        return null;
    }
}
