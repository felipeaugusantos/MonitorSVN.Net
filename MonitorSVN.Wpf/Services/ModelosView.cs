namespace MonitorSVN.Services;

/// <summary>Logica pura da janela Modelos: comparacao entre modelos, busca, ordem, causa de erro e textos.</summary>
public static class ModelosView
{
    public sealed record Diff(IReadOnlyList<string> OnlyMine, IReadOnlyList<string> OnlyOther, int Both);

    public static Diff Compare(IEnumerable<string> mine, IEnumerable<string> other)
    {
        var m = mine.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var o = other.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var mset = new HashSet<string>(m, StringComparer.OrdinalIgnoreCase);
        var oset = new HashSet<string>(o, StringComparer.OrdinalIgnoreCase);
        return new Diff(m.Where(x => !oset.Contains(x)).ToList(), o.Where(x => !mset.Contains(x)).ToList(), m.Count(x => oset.Contains(x)));
    }

    public static string DiffText(Diff d, string otherName) =>
        $"{d.OnlyMine.Count} só neste · {d.OnlyOther.Count} só em {otherName} · {d.Both} em comum";

    /// <summary>Todas as palavras digitadas precisam aparecer no nome (sem diferenciar maiusculas). Vazio casa com tudo.</summary>
    public static bool Matches(string lib, string? query)
    {
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return words.All(w => lib.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    public static List<string> Sort(IEnumerable<string> libs, bool ascending) =>
        (ascending ? libs.OrderBy(l => l, StringComparer.OrdinalIgnoreCase) : libs.OrderByDescending(l => l, StringComparer.OrdinalIgnoreCase)).ToList();

    /// <summary>Causa provavel, em palavras simples, de nao conseguir ler a pasta do modelo.</summary>
    public static string ErrorCause(Exception ex) => ex switch
    {
        DirectoryNotFoundException => "A pasta do modelo não existe. Confira a pasta raiz de geração em Configurações.",
        FileNotFoundException => "O _FechamentoArquivos.bat não foi encontrado (ou há mais de um) nessa pasta.",
        UnauthorizedAccessException => "Sem permissão para ler essa pasta.",
        _ => "A pasta não respondeu (rede fora do ar ou lenta) ou o arquivo está em uso.",
    };

    /// <summary>Texto que parece um nome de lib (uma linha, sem espacos, so letras, numeros, ponto, traco e sublinhado).</summary>
    public static bool LooksLikeLibName(string? text)
    {
        var t = (text ?? "").Trim();
        return t.Length is >= 2 and <= 80 && t.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-');
    }

    public static string JoinLines(IEnumerable<string> items) => string.Join(Environment.NewLine, items);

    /// <summary>"Existe em: A, B. Não existe em: C." (lista nula = nao foi possivel ler esse modelo).</summary>
    public static string WhereText(string lib, IReadOnlyDictionary<string, IReadOnlyList<string>?> byModel)
    {
        var has = byModel.Where(kv => kv.Value is not null && kv.Value.Contains(lib, StringComparer.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList();
        var not = byModel.Where(kv => kv.Value is not null && !kv.Value.Contains(lib, StringComparer.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList();
        var unread = byModel.Where(kv => kv.Value is null).Select(kv => kv.Key).ToList();
        var parts = new List<string> { has.Count > 0 ? "Existe em: " + string.Join(", ", has) + "." : "Não existe em nenhum modelo lido." };
        if (not.Count > 0 && has.Count > 0) parts.Add("Não existe em: " + string.Join(", ", not) + ".");
        if (unread.Count > 0) parts.Add("Não foi possível ler: " + string.Join(", ", unread) + ".");
        return string.Join(Environment.NewLine, parts);
    }

    public static string ReadStamp(DateTime read, DateTime? fileChanged) =>
        $"lido às {read:HH:mm}" + (fileChanged is { } c ? $" · arquivo alterado em {c:dd/MM HH:mm}" : "");

    public static List<string> PushRecent(IEnumerable<string> list, string term, int max = 5)
    {
        var t = term.Trim();
        var result = list.Where(x => !string.Equals(x, t, StringComparison.OrdinalIgnoreCase)).ToList();
        if (t.Length > 0) result.Insert(0, t);
        return result.Take(max).ToList();
    }

    public static string SelectionText(int selected, int shown) =>
        selected == 0 ? "" : selected == 1 ? "1 selecionada" : $"{selected} selecionadas de {shown}";

    /// <summary>Lib incluida e lib removida entre duas leituras (para rolar ate ela e oferecer "Desfazer").</summary>
    public static (string? Added, string? Removed) Changed(IEnumerable<string> before, IEnumerable<string> after)
    {
        var b = new HashSet<string>(before, StringComparer.OrdinalIgnoreCase);
        var a = new HashSet<string>(after, StringComparer.OrdinalIgnoreCase);
        return (a.FirstOrDefault(x => !b.Contains(x)), b.FirstOrDefault(x => !a.Contains(x)));
    }

    public static string CountLabel(string model, int? count, bool loading) =>
        count is { } n ? $"{model} · {n:N0}" : loading ? model + " · …" : model;
}
