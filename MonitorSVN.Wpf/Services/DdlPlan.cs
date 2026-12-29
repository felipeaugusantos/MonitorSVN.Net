using System.Text;
using System.Text.RegularExpressions;

namespace MonitorSVN.Services;

/// <summary>Termos da busca da Conferencia de DDL: texto livre e os operadores req:, banco:, autor:, versao: e objeto:.</summary>
public sealed record DdlSearchSpec(List<string> Free, List<string> Reqs, List<string> Databases, List<string> Authors, List<string> Versions, List<string> Objects)
{
    public bool IsEmpty => Free.Count + Reqs.Count + Databases.Count + Authors.Count + Versions.Count + Objects.Count == 0;
}

/// <summary>
/// Regras da janela Conferencia de DDL que nao dependem de WPF: idade dos pendentes, busca com operadores,
/// frase-resumo, lista de requisitos e resumo curto. So texto e contas: nada toca em banco.
/// </summary>
public static class DdlPlan
{
    public const int WarnDays = 3;
    public const int LateDays = 7;

    // ------------------------------------------------------------ idade
    public static int Days(DateTime when, DateTime now) => Math.Max(0, (now.Date - when.Date).Days);

    /// <summary>0 = normal, 1 = atencao (mais de 3 dias), 2 = atrasado (mais de 7 dias).</summary>
    public static int Level(DateTime when, DateTime now)
    {
        var d = Days(when, now);
        return d > LateDays ? 2 : d > WarnDays ? 1 : 0;
    }

    public static string AgeText(DateTime when, DateTime now)
    {
        var d = Days(when, now);
        return d == 0 ? "hoje" : d == 1 ? "ontem" : $"há {d} dias";
    }

    public static string LevelText(int level) => level switch { 2 => "Atrasado", 1 => "Atenção", _ => "Em dia" };

    // ------------------------------------------------------------ frase-resumo
    public static string Headline(int pending, int applied, int ignored, int databases, int? oldestDays, TimeSpan? updatedAgo)
    {
        var parts = new List<string>();
        if (pending == 0) parts.Add("Nada pendente");
        else
        {
            var p = $"{pending:N0} não aplicado{(pending == 1 ? "" : "s")}";
            if (databases > 0) p += $" em {databases:N0} banco{(databases == 1 ? "" : "s")}";
            parts.Add(p);
            if (oldestDays is { } d) parts.Add(d == 0 ? "o mais antigo é de hoje" : $"o mais antigo tem {d} dia{(d == 1 ? "" : "s")}");
        }
        parts.Add($"{applied:N0} aplicado{(applied == 1 ? "" : "s")}");
        if (ignored > 0) parts.Add($"{ignored:N0} ignorado{(ignored == 1 ? "" : "s")}");
        if (updatedAgo is { } u) parts.Add(u.TotalMinutes < 1 ? "atualizado agora" : u.TotalHours < 1 ? $"atualizado há {(int)u.TotalMinutes} min" : $"atualizado há {(int)u.TotalHours} h");
        return string.Join(" · ", parts);
    }

    // ------------------------------------------------------------ agrupar
    public static readonly string[] GroupModes = { "Sem grupo", "Por requisito", "Por versão", "Por banco" };

    public static string? GroupProperty(int mode) => mode switch { 1 => "ReqText", 2 => "Version", 3 => "DatabaseText", _ => null };

    public static string GroupHeader(string name, int count) => $"{(string.IsNullOrWhiteSpace(name) ? "(nenhum)" : name)} — {count:N0} linha{(count == 1 ? "" : "s")}";

    // ------------------------------------------------------------ requisitos
    /// <summary>"1234, 1240, 1255" (sem repetir, em ordem), para colar no chat.</summary>
    public static string ReqList(IEnumerable<int> reqs) => string.Join(", ", reqs.Distinct().OrderBy(r => r));

    // ------------------------------------------------------------ busca
    private static readonly Regex Operator = new(@"(?<op>req|banco|autor|vers(?:ã|a)o|objeto)\s*:\s*(?:""(?<q>[^""]*)""|(?<v>\S+))", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static DdlSearchSpec ParseSearch(string text)
    {
        var spec = new DdlSearchSpec(new(), new(), new(), new(), new(), new());
        var rest = Operator.Replace(text ?? "", m =>
        {
            var v = (m.Groups["q"].Success ? m.Groups["q"].Value : m.Groups["v"].Value).Trim();
            if (v.Length == 0) return " ";
            var op = m.Groups["op"].Value.ToLowerInvariant();
            if (op == "req") spec.Reqs.Add(v);
            else if (op == "banco") spec.Databases.Add(v);
            else if (op == "autor") spec.Authors.Add(v);
            else if (op.StartsWith("vers")) spec.Versions.Add(v);
            else spec.Objects.Add(v);
            return " ";
        });
        spec.Free.AddRange(rest.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return spec;
    }

    private static bool Has(string? s, string q) => s?.Contains(q, StringComparison.OrdinalIgnoreCase) == true;

    public static bool Matches(DdlSearchSpec spec, int req, string version, string database, string author, string objects)
    {
        foreach (var f in spec.Free)
            if (!(Has(req.ToString(), f) || Has(version, f) || Has(database, f) || Has(author, f) || Has(objects, f))) return false;
        foreach (var r in spec.Reqs) if (!Has(req.ToString(), r)) return false;
        foreach (var d in spec.Databases) if (!Has(database, d)) return false;
        foreach (var a in spec.Authors) if (!Has(author, a)) return false;
        foreach (var v in spec.Versions) if (!Has(version, v)) return false;
        foreach (var o in spec.Objects) if (!Has(objects, o)) return false;
        return true;
    }

    public const string SearchHint = "Ex.: 1234 · banco:AUTCOM · autor:felipe · versão:48.2 · objeto:PEDIDO (Ctrl+F)";

    // ------------------------------------------------------------ resumo curto
    /// <summary>Resumo de uma linha por pasta, para colar no chat ou num e-mail.</summary>
    public static string ShortSummary(int req, string statusText, IEnumerable<(string Folder, string? Database, int Pending, int Applied, int Manual)> folders)
    {
        var sb = new StringBuilder($"Req {req}: {statusText}");
        foreach (var f in folders)
        {
            var bits = new List<string>();
            if (f.Pending > 0) bits.Add($"{f.Pending} pendente{(f.Pending == 1 ? "" : "s")}");
            if (f.Applied > 0) bits.Add($"{f.Applied} aplicado{(f.Applied == 1 ? "" : "s")}");
            if (f.Manual > 0) bits.Add($"{f.Manual} à mão");
            sb.Append("\r\n- ").Append(f.Folder);
            if (!string.IsNullOrEmpty(f.Database)) sb.Append(" (").Append(f.Database).Append(')');
            sb.Append(": ").Append(bits.Count > 0 ? string.Join(", ", bits) : "nada a conferir");
        }
        return sb.ToString();
    }

    /// <summary>Etiqueta da pasta no resultado: o que o monitor conclui dela.</summary>
    public static string FolderState(int pending, int applied, int manual) =>
        pending > 0 ? "Não aplicado" : manual > 0 ? "Conferir à mão" : applied > 0 ? "Aplicado" : "Sem DDL";

    // ------------------------------------------------------------ estados vazios
    public static string PendingEmpty(bool hasFilter) => hasFilter
        ? "Nenhum requisito com esse filtro.\nApague a busca, limpe os atalhos ou escolha “Todos os bancos”."
        : "Nenhum script pendente.\nTudo que o monitor viu já foi aplicado. Atualize (F5) para reconferir.";
}
