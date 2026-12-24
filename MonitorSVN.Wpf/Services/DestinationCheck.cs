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

    public static DestinationInfo Describe(string folderName, bool cloud, IReadOnlyList<string> roots, IReadOnlyList<string> found)
    {
        var kind = Kind(cloud);
        switch (found.Count)
        {
            case 1:
                return new(DestLevel.Ok, $"{kind} ✓ {Relative(found[0], roots)}", "Vai ser copiada para:" + Environment.NewLine + found[0]);
            case > 1:
                return new(DestLevel.Multiple, $"{kind} ⚠ {found.Count} destinos",
                    "Há mais de uma pasta com este nome; ao copiar você escolhe qual:" + Environment.NewLine + string.Join(Environment.NewLine, found));
            default:
                var names = string.Join(" ou ", CopyRules.DestinationNames(folderName, cloud));
                var proposed = roots.Any(r => string.Equals(r.TrimEnd('\\'), CopyRules.IndividualRoot, StringComparison.OrdinalIgnoreCase))
                    ? CopyRules.NewDestinationFor(folderName, cloud) : null;
                var tip = $"Não há pasta chamada {names} nos destinos de cópia. " +
                          (proposed is null ? "Crie a pasta antes de copiar." : "Ao copiar, será proposto criar: " + proposed);
                return new(DestLevel.Missing, $"{kind} ✗ sem pasta de destino", tip);
        }
    }
}
