using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace MonitorSVN.Services;

public enum LibDiffKind { Same, Add, Del, Gap }

public sealed record LibDiffLine(LibDiffKind Kind, string Text);

/// <summary>Diferenca de um destino (arquivos e job): linhas com contexto, mais a contagem de linhas novas e retiradas.</summary>
public sealed record PlanDiff(List<LibDiffLine> Lines, int Added, int Removed)
{
    public string CountText => Added == 0 && Removed == 0 ? "sem mudança" : $"+{Added} −{Removed}";
}

public sealed record LibCheckItem(bool Ok, string Text);

public sealed record LibNameInfo(List<string> ExistsIn, string? Similar);

/// <summary>
/// Regras das janelas Incluir/Remover lib que nao dependem de WPF: grupos de modelos, pendencias, diferenca da previa,
/// conferencia do nome, textos de confirmacao e relatorio. So texto e leitura de arquivos: nada e gravado aqui.
/// </summary>
public static class LibPlan
{
    // ------------------------------------------------------------ grupos de modelos
    private static string Family(string template)
    {
        foreach (var tok in template.Split('_', ' ', '-', '.'))
            if (tok.Length > 0 && char.IsLetter(tok[0])) return tok;
        return "Outros";
    }

    /// <summary>Modelos agrupados pela familia do nome (primeiro pedaco com letras). Sem ganho (um grupo so, ou um grupo por modelo): devolve um grupo unico.</summary>
    public static List<(string Name, List<string> Items)> GroupTemplates(IEnumerable<string> templates)
    {
        var list = templates.ToList();
        var groups = list.GroupBy(Family, StringComparer.OrdinalIgnoreCase).Select(g => (g.Key, g.ToList())).ToList();
        if (groups.Count <= 1 || groups.Count == list.Count) return new() { ("Todos", list) };
        return groups.OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ------------------------------------------------------------ pendencias
    public static List<LibCheckItem> Checklist(bool? nameOk, bool? foldersOk, int targets, bool hasPreview, bool stale, int changeable)
    {
        var l = new List<LibCheckItem>();
        if (nameOk is { } n) l.Add(new(n, n ? "nome válido" : "falta um nome válido"));
        if (foldersOk is { } f) l.Add(new(f, f ? "pastas informadas" : "faltam as pastas"));
        l.Add(new(targets > 0, targets > 0 ? $"{targets:N0} destino{(targets == 1 ? "" : "s")}" : "nenhum modelo marcado"));
        if (!hasPreview) l.Add(new(false, "falta visualizar"));
        else if (stale) l.Add(new(false, "prévia desatualizada"));
        else l.Add(new(changeable > 0, changeable > 0 ? $"{changeable:N0} a alterar" : "nada a alterar"));
        return l;
    }

    public static string ChecklistText(IEnumerable<LibCheckItem> items) => string.Join("  ·  ", items.Select(i => (i.Ok ? "✓ " : "✗ ") + i.Text));

    /// <summary>Por que o botao esta desligado (vazio quando esta tudo certo).</summary>
    public static string WhyDisabled(IEnumerable<LibCheckItem> items, string action) =>
        items.FirstOrDefault(i => !i.Ok) is { } bad ? $"{action} ainda não: {bad.Text}." : "";

    // ------------------------------------------------------------ varias libs
    /// <summary>Nomes de lib de um texto (um por linha; aceita tambem virgula, ponto e virgula e espaco), sem repetir.</summary>
    public static List<string> ParseNames(string? text) =>
        Regex.Split(text ?? "", @"[\s,;]+").Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Aviso do nome para varias libs: quais ja existem nos modelos e quais lembram uma lib existente.</summary>
    public static string MultiNameInfoText(IReadOnlyList<string> names, IReadOnlyDictionary<string, HashSet<string>> libsByTemplate, int totalTemplates)
    {
        if (names.Count == 1) return NameInfoText(CheckName(names[0], libsByTemplate), totalTemplates);
        var infos = names.Select(n => (n, i: CheckName(n, libsByTemplate))).ToList();
        var parts = new List<string>();
        var exist = infos.Where(x => x.i.ExistsIn.Count > 0).ToList();
        if (exist.Count > 0) parts.Add("Já existe(m) nos modelos: " + string.Join(", ", exist.Select(x => $"{x.n} ({x.i.ExistsIn.Count:N0} de {totalTemplates:N0})")) + ".");
        var sim = infos.Where(x => x.i.Similar is not null).ToList();
        if (sim.Count > 0) parts.Add("Parecida(s): " + string.Join(", ", sim.Select(x => $"{x.n} ~ {x.i.Similar}")) + ".");
        return string.Join(" ", parts);
    }

    /// <summary>Texto do resultado ao gravar varias libs: as que entraram e as que falharam (cada uma e gravada separada).</summary>
    public static string ApplySummary(IReadOnlyList<(string Lib, int Destinations)> done, IReadOnlyList<(string Lib, string Error)> failed)
    {
        var total = done.Count + failed.Count;
        var sb = new StringBuilder();
        if (failed.Count == 0)
            sb.Append(total == 1 ? $"Lib {done[0].Lib} incluída em {done[0].Destinations:N0} pasta(s)/job(s)."
                                 : $"{done.Count:N0} libs incluídas: " + string.Join(", ", done.Select(d => $"{d.Lib} ({d.Destinations:N0})")) + ".");
        else
        {
            sb.Append($"{done.Count:N0} de {total:N0} libs incluídas");
            if (done.Count > 0) sb.Append(": " + string.Join(", ", done.Select(d => $"{d.Lib} ({d.Destinations:N0})")));
            sb.Append(".\nNão entraram:");
            foreach (var f in failed) sb.Append($"\n  - {f.Lib}: {f.Error}");
            sb.Append("\nCorrija e tente de novo só as que faltaram.");
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------ nome
    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (char.ToLowerInvariant(a[i - 1]) == char.ToLowerInvariant(b[j - 1]) ? 0 : 1));
        return d[a.Length, b.Length];
    }

    /// <summary>Onde a lib ja existe (modelo -> libs) e, se nao for igual, o nome parecido mais proximo.</summary>
    public static LibNameInfo CheckName(string name, IReadOnlyDictionary<string, HashSet<string>> libsByTemplate)
    {
        name = name.Trim();
        var exists = libsByTemplate.Where(kv => kv.Value.Contains(name)).Select(kv => kv.Key).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        string? similar = null;
        if (name.Length >= 4)
            similar = libsByTemplate.Values.SelectMany(v => v)
                .Where(l => !l.Equals(name, StringComparison.Ordinal) && Distance(l, name) <= (name.Length >= 8 ? 2 : 1))
                .OrderBy(l => Distance(l, name)).ThenBy(l => l, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        return new LibNameInfo(exists, similar);
    }

    public static string NameInfoText(LibNameInfo i, int totalTemplates)
    {
        var parts = new List<string>();
        if (i.ExistsIn.Count > 0) parts.Add($"Já existe em {i.ExistsIn.Count:N0} de {totalTemplates:N0} modelo(s).");
        if (i.Similar is not null) parts.Add($"Parecido com a lib existente “{i.Similar}”: confira se não é a mesma.");
        return string.Join(" ", parts);
    }

    // ------------------------------------------------------------ diferenca
    private static List<string> Split(string s) => s.Replace("\r\n", "\n").Split('\n').ToList();

    public static PlanDiff Diff(string oldText, string newText, int context = 2)
    {
        var a = oldText.Length == 0 ? new List<string>() : Split(oldText);
        var b = newText.Length == 0 ? new List<string>() : Split(newText);
        var pre = 0;
        while (pre < a.Count && pre < b.Count && a[pre] == b[pre]) pre++;
        var suf = 0;
        while (suf < a.Count - pre && suf < b.Count - pre && a[a.Count - 1 - suf] == b[b.Count - 1 - suf]) suf++;
        var ma = a.GetRange(pre, a.Count - pre - suf);
        var mb = b.GetRange(pre, b.Count - pre - suf);
        var mid = new List<LibDiffLine>();
        if ((long)ma.Count * mb.Count > 4_000_000)
        {
            mid.AddRange(ma.Select(x => new LibDiffLine(LibDiffKind.Del, x)));
            mid.AddRange(mb.Select(x => new LibDiffLine(LibDiffKind.Add, x)));
        }
        else
        {
            var t = new int[ma.Count + 1, mb.Count + 1];
            for (var i = ma.Count - 1; i >= 0; i--)
                for (var j = mb.Count - 1; j >= 0; j--)
                    t[i, j] = ma[i] == mb[j] ? t[i + 1, j + 1] + 1 : Math.Max(t[i + 1, j], t[i, j + 1]);
            int x = 0, y = 0;
            while (x < ma.Count && y < mb.Count)
            {
                if (ma[x] == mb[y]) { mid.Add(new LibDiffLine(LibDiffKind.Same, ma[x])); x++; y++; }
                else if (t[x + 1, y] >= t[x, y + 1]) mid.Add(new LibDiffLine(LibDiffKind.Del, ma[x++]));
                else mid.Add(new LibDiffLine(LibDiffKind.Add, mb[y++]));
            }
            while (x < ma.Count) mid.Add(new LibDiffLine(LibDiffKind.Del, ma[x++]));
            while (y < mb.Count) mid.Add(new LibDiffLine(LibDiffKind.Add, mb[y++]));
        }
        var all = new List<LibDiffLine>();
        all.AddRange(a.Take(pre).Select(x => new LibDiffLine(LibDiffKind.Same, x)));
        all.AddRange(mid);
        all.AddRange(a.Skip(a.Count - suf).Select(x => new LibDiffLine(LibDiffKind.Same, x)));
        // so as linhas que mudam, com algumas de contexto; o resto vira "…"
        var keep = new bool[all.Count];
        for (var i = 0; i < all.Count; i++)
            if (all[i].Kind is LibDiffKind.Add or LibDiffKind.Del)
                for (var k = Math.Max(0, i - context); k <= Math.Min(all.Count - 1, i + context); k++) keep[k] = true;
        var res = new List<LibDiffLine>();
        var gap = false;
        for (var i = 0; i < all.Count; i++)
        {
            if (keep[i]) { res.Add(all[i]); gap = false; }
            else if (!gap && res.Count > 0 && i < all.Count) { res.Add(new LibDiffLine(LibDiffKind.Gap, "…")); gap = true; }
        }
        if (res.Count > 0 && res[^1].Kind == LibDiffKind.Gap) res.RemoveAt(res.Count - 1);
        return new PlanDiff(res, all.Count(l => l.Kind == LibDiffKind.Add), all.Count(l => l.Kind == LibDiffKind.Del));
    }

    private static string Read(string? path)
    {
        // Latin1, como o plano le e grava: as duas pontas da comparacao precisam da mesma leitura
        try { return path is not null && File.Exists(path) ? File.ReadAllText(path, Encoding.Latin1) : ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ""; }
    }

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    /// <summary>
    /// Uma linha lida em Latin1 (byte a byte) como o usuario a ve no editor: se os bytes sao UTF-8, decodifica;
    /// senao o arquivo e ANSI e o texto ja esta certo. So para a previa: a gravacao continua byte a byte.
    /// </summary>
    private static string ForDisplay(string line)
    {
        if (line.Any(c => c > 0xFF)) return line;   // arquivo com BOM: ja veio decodificado
        try { return StrictUtf8.GetString(Encoding.Latin1.GetBytes(line)); }
        catch (DecoderFallbackException) { return line; }
    }

    /// <summary>Diferenca de um destino: arquivos do modelo (.bat, .txt, .cmd) e o job do Jenkins. So le; nada e gravado.</summary>
    public static PlanDiff DiffFor(TemplatePlan p)
    {
        var lines = new List<LibDiffLine>();
        int add = 0, del = 0;
        void One(string title, string oldText, string newText, bool bytes = true)
        {
            var d = Diff(oldText, newText);
            if (d.Added == 0 && d.Removed == 0) return;
            if (lines.Count > 0) lines.Add(new LibDiffLine(LibDiffKind.Gap, ""));
            lines.Add(new LibDiffLine(LibDiffKind.Gap, "— " + title + " —"));
            lines.AddRange(bytes ? d.Lines.Select(l => l with { Text = ForDisplay(l.Text) }) : d.Lines);
            add += d.Added; del += d.Removed;
        }
        if (p.Error is not null || p.AlreadyExists || p.NotFound) return new PlanDiff(lines, 0, 0);
        if (p.BatPath is not null && p.NewBat is not null) One(p.BatPath, Read(p.BatPath), p.NewBat);
        if (p.BkpPath is not null && p.NewBkp is not null) One(p.BkpPath, Read(p.BkpPath), p.NewBkp);
        if (p.CmdPath is not null)
        {
            if (p.DeleteCmd) One(p.CmdPath + " (removido)", Read(p.CmdPath), "");
            else if (p.NewCmd is not null) One(p.CmdPath + " (novo)", Read(p.CmdPath), p.NewCmd);
        }
        if (p.NewJobConfig is not null) One($"Jenkins: job '{p.Template}'", p.OldJobConfig ?? "", p.NewJobConfig, bytes: false);
        return new PlanDiff(lines, add, del);
    }

    // ------------------------------------------------------------ textos
    public static string ConfirmText(string lib, bool removal, int destinations, int skipped, bool jenkins, bool days, string backupRoot)
    {
        var sb = new StringBuilder();
        sb.Append(removal ? $"Remover a lib {lib} de {destinations:N0} pasta(s)/job(s)" : $"Gravar a lib {lib} em {destinations:N0} pasta(s)/job(s)");
        sb.Append(days ? " (modelos e versões de hoje)." : " (modelos).");
        sb.Append(jenkins ? "\nO job-modelo no Jenkins também será atualizado." : "\nO Jenkins não será alterado.");
        if (skipped > 0) sb.Append($"\n{skipped:N0} destino(s) serão ignorados (veja o resumo).");
        sb.Append($"\nOs arquivos originais serão copiados para {backupRoot}.");
        return sb.ToString();
    }

    public static bool NameConfirmed(string typed, string lib) => string.Equals(typed.Trim(), lib.Trim(), StringComparison.OrdinalIgnoreCase);

    public static string Report(string lib, bool removal, IEnumerable<string> destinations, string? backup, DateTime when) =>
        $"{when:dd/MM/yyyy HH:mm} · {(removal ? "Lib removida" : "Lib incluída")}: {lib}\r\nDestinos:\r\n" +
        string.Join("\r\n", destinations.Select(d => "  - " + d)) + (backup is null ? "" : $"\r\nCópia dos originais: {backup}");

    public static string HistoryLine(string lib, bool removal, int destinations, DateTime when) =>
        $"{when:HH:mm} · {(removal ? "removida" : "incluída")} {lib} ({destinations:N0} destino{(destinations == 1 ? "" : "s")})";

    public static string RestoreText(string backup) =>
        "Para voltar ao que era antes:\n\n1. Abra a pasta de backups:\n   " + backup +
        "\n2. Copie os arquivos de lá de volta para a pasta de cada modelo (o nome do arquivo mostra o destino).\n" +
        "3. Se o job do Jenkins foi alterado, o config.xml original também está lá: cole-o no job.\n\n" +
        "O app não restaura sozinho: nada é gravado até você copiar os arquivos.";
}
