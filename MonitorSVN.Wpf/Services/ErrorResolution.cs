using MonitorSVN.Models;

namespace MonitorSVN.Services;

/// <summary>
/// Diz se um erro de geracao ja foi resolvido: existe, na mesma versao, uma revisao mais nova que gerou com sucesso.
/// Erro "sem solucao" = ainda nao ha uma geracao boa depois dele.
/// </summary>
public static class ErrorResolution
{
    /// <summary>Primeira revisao Gerada, mais nova que o erro, da mesma versao (nulo = sem solucao).</summary>
    public static LogEntry? FindResolver(LogEntry error, IReadOnlyList<LogEntry> all)
    {
        if (error.Status != BuildStatus.Error) return null;
        return all
            .Where(c => !ReferenceEquals(c, error) && !c.Dismissed && c.Status == BuildStatus.Generated &&
                        string.Equals(c.Version, error.Version, StringComparison.OrdinalIgnoreCase) && IsNewer(c, error))
            .OrderBy(c => c.Timestamp).ThenBy(c => Rev(c) ?? long.MaxValue)
            .FirstOrDefault();
    }

    private static long? Rev(LogEntry e) => long.TryParse(e.Revision?.TrimStart('r', 'R'), out var n) ? n : null;

    private static bool IsNewer(LogEntry candidate, LogEntry error) =>
        Rev(candidate) is { } a && Rev(error) is { } b ? a > b : candidate.Timestamp > error.Timestamp;

    /// <summary>Atualiza <see cref="LogEntry.ResolvedBy"/> de todos os erros. Devolve (sem solucao, resolvidos).</summary>
    public static (int Unresolved, int Resolved) Apply(IEnumerable<LogEntry> entries)
    {
        var list = entries.Where(e => !e.Dismissed).ToList();
        int open = 0, done = 0;
        foreach (var e in list)
        {
            if (e.Status != BuildStatus.Error) { e.ResolvedBy = null; continue; }
            e.ResolvedBy = FindResolver(e, list);
            if (e.ResolvedBy is null) open++; else done++;
        }
        return (open, done);
    }

    /// <summary>Texto do painel de detalhe de um erro: o que houve, quem provavelmente causou e se ja foi resolvido.</summary>
    public static string Describe(LogEntry e)
    {
        var lines = new List<string> { $"r{e.Revision} · {e.Version} · {e.Author} — erro na geração" };
        lines.Add(string.IsNullOrWhiteSpace(e.ErrorDetail) ? "Sem detalhe do erro (veja o log do Jenkins)." : e.ErrorDetail.Trim());
        if (!string.IsNullOrWhiteSpace(e.Suspect)) lines.Add("Provável responsável: " + e.Suspect);
        lines.Add(e.ResolvedBy is { } r
            ? $"Resolvido: a revisão r{r.Revision} desta versão gerou com sucesso em {r.Timestamp:dd/MM HH:mm}."
            : "Sem solução: corrija a causa e faça um novo commit nesta versão, ou use Reprocessar (botão direito na linha). " +
              "Se o erro não importa mais, use Excluir.");
        return string.Join(Environment.NewLine, lines);
    }
}
