using MonitorSVN.Models;

namespace MonitorSVN.Services;

public enum DestLevel { None, Ok, Multiple, Missing }

/// <summary>O que a coluna Destino mostra para Local ou Cloud: texto curto, nivel (cor) e dica com o caminho completo.</summary>
public sealed record DestinationInfo(DestLevel Level, string Text, string Tip)
{
    public static readonly DestinationInfo None = new(DestLevel.None, "", "");
}

/// <summary>
/// Confere, sem copiar nada, em qual subpasta de cada destino de rede uma versao pronta vai ser copiada. A busca e a mesma da janela
/// Copiar (<see cref="DestinationFinder"/>): pasta com o nome da versao abaixo das pastas de destino.
/// </summary>
public static class DestinationCheck
{
    /// <summary>Pronta para copiar: gerada e com a pasta (Local ou Cloud) fechada, isto e, tudo em ZIP.</summary>
    public static bool IsReady(LogEntry e, bool cloud) =>
        !e.Dismissed && e.Status == BuildStatus.Generated && (cloud ? e.CloudClosed : e.LocalClosed);

    public static string Kind(bool cloud) => cloud ? "Cloud" : "Local";

    /// <summary>Caminho a partir da pasta de destino em que foi achado ("74.150\379.48.2.30.74.150.100"); sem correspondencia, o caminho inteiro.</summary>
    public static string Relative(string path, IReadOnlyList<string> roots)
    {
        var root = roots.Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => r.TrimEnd('\\', '/'))
            .Where(r => path.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Length).FirstOrDefault();
        return root is null ? path : path[(root.Length + 1)..];
    }

    public static DestinationInfo Unreachable(bool cloud, IReadOnlyList<string> roots) =>
        new(DestLevel.Missing, $"{Kind(cloud)} ✗ destino inacessível",
            "Nenhuma das pastas de destino foi encontrada (rede fora do ar ou sem acesso):" + Environment.NewLine + string.Join(Environment.NewLine, roots));

    /// <summary>
    /// <paramref name="verdict"/>/<paramref name="latest"/>: resultado da regra da ultima release (<see cref="ReleaseRules"/>);
    /// Unknown quando o Jenkins nao foi consultado.
    /// </summary>
    public static DestinationInfo Describe(string folderName, bool cloud, IReadOnlyList<string> roots, IReadOnlyList<string> found,
        ReleaseVerdict verdict = ReleaseVerdict.Unknown, string? latest = null)
    {
        var kind = Kind(cloud);
        var ruleTip = verdict switch
        {
            ReleaseVerdict.Latest => "Última release da versão: o destino é VERSOES.",
            ReleaseVerdict.NotLatest => $"Não é a última release (a última é {latest}): o destino é _VERSOES_INDIVIDUAIS.",
            _ => null
        };
        string Tip(string text) => ruleTip is null ? text : text + Environment.NewLine + ruleTip;
        switch (found.Count)
        {
            case 1:
                var wrong = verdict == ReleaseVerdict.NotLatest && CopyRules.IsInside(found[0], CopyRules.DefaultTargetRoots[0])
                         || verdict == ReleaseVerdict.Latest && CopyRules.IsInside(found[0], CopyRules.IndividualRoot);
                if (wrong)
                    return new(DestLevel.Multiple,
                        $"{kind} ⚠ {Relative(found[0], roots)} · {(verdict == ReleaseVerdict.Latest ? "é a última release" : "não é a última")}",
                        Tip("Destino encontrado:" + Environment.NewLine + found[0]) + " Fora do lugar pela regra.");
                return new(DestLevel.Ok, $"{kind} ✓ {Relative(found[0], roots)}", Tip("Vai ser copiada para:" + Environment.NewLine + found[0]));
            case > 1:
                return new(DestLevel.Multiple, $"{kind} ⚠ {found.Count} destinos",
                    "Há mais de uma pasta com este nome; ao copiar você escolhe qual:" + Environment.NewLine + string.Join(Environment.NewLine, found));
            default:
                var names = string.Join(" ou ", CopyRules.DestinationNames(folderName, cloud));
                var proposed = roots.Any(r => string.Equals(r.TrimEnd('\\'), CopyRules.IndividualRoot, StringComparison.OrdinalIgnoreCase))
                    ? CopyRules.NewDestinationFor(folderName, cloud) : null;
                var tip = $"Não há pasta chamada {names} nos destinos de cópia. " +
                          (proposed is null ? "Crie a pasta antes de copiar." : "Ao copiar, será proposto criar: " + proposed);
                return new(DestLevel.Missing, $"{kind} ✗ sem pasta de destino", Tip(tip));
        }
    }
}
