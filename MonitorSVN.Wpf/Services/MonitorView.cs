using System.Text;
using MonitorSVN.Models;

namespace MonitorSVN.Services;

/// <summary>Textos e regras de apresentacao da aba Monitor (so leitura: nada aqui altera pastas, Jenkins ou SVN).</summary>
public static class MonitorView
{
    public const string StepClose = "Fechar";
    public const string StepCopy = "Copiar";
    public const string StepReprocess = "Reprocessar";

    /// <summary>Proximo passo sugerido para a linha: Fechar (pasta aberta e gerada), Copiar (pronta para a rede), Reprocessar (erro sem solucao) ou vazio.</summary>
    public static string NextStep(LogEntry e)
    {
        if (e.Dismissed || e.IsChild && e.Status == BuildStatus.Ignored) return "";
        if (e.CanClose) return StepClose;
        if (DestinationCheck.IsReady(e, false) || DestinationCheck.IsReady(e, true)) return StepCopy;
        if (e.Status == BuildStatus.Error && e.ResolvedBy is null) return StepReprocess;
        return "";
    }

    public static string NextStepTip(string step) => step switch
    {
        StepClose => "Próximo passo: compactar a pasta aberta da versão.",
        StepCopy => "Próximo passo: copiar a versão pronta para a rede.",
        StepReprocess => "Próximo passo: reprocessar este erro (pede confirmação).",
        _ => ""
    };

    /// <summary>O que esta impedindo a versao de seguir (vazio = nada). Texto para o painel de detalhe.</summary>
    public static string Blocker(LogEntry e)
    {
        if (e.Status == BuildStatus.Pending) return "Aguardando o disparo da geração no Jenkins.";
        if (e.Status == BuildStatus.InProgress) return "O Jenkins está gerando a versão.";
        if (e.Status == BuildStatus.Error) return e.ResolvedBy is null ? "A geração terminou com erro e ainda não há uma revisão posterior que tenha gerado." : $"O erro já foi resolvido pela r{e.ResolvedBy.Revision}.";
        if (e.Status == BuildStatus.Ignored) return "Existe um commit mais novo desta versão; este não gera sozinho.";
        if (e.Status != BuildStatus.Generated) return "";
        if (e.HasPendingDdl) return "Há script DDL ainda não aplicado (veja a Conferência de DDL).";
        if (e.CanClose) return e.CanCloseLocal && e.CanCloseCloud ? "Falta fechar as pastas Local e Cloud." : $"Falta fechar a pasta {(e.CanCloseCloud ? "Cloud" : "Local")}.";
        foreach (var cloud in new[] { false, true })
        {
            var d = cloud ? e.CloudDest : e.LocalDest;
            if (DestinationCheck.IsReady(e, cloud) && d.Level == DestLevel.Missing) return $"{DestinationCheck.Kind(cloud)}: a pasta de destino na rede não foi encontrada.";
            if (DestinationCheck.IsReady(e, cloud) && d.Level == DestLevel.Multiple) return $"{DestinationCheck.Kind(cloud)}: há mais de uma pasta de destino; você escolhe ao copiar.";
        }
        return DestinationCheck.IsReady(e, false) || DestinationCheck.IsReady(e, true) ? "Pronta para copiar para a rede." : "";
    }

    /// <summary>Linha do tempo da versao: commit, geracao, fechamento e destino, com horarios e o que falta.</summary>
    public static string Timeline(LogEntry e)
    {
        var sb = new StringBuilder();
        sb.Append($"r{e.Revision} · {e.Version} · {e.Author}").AppendLine();
        sb.Append($"Commit: {e.Timestamp:dd/MM HH:mm}");
        sb.Append("   →   Geração: ").Append(e.GenerationText);
        if (e.BuildNumber is { } n) sb.Append($" (build #{n})");
        if (e.Status != BuildStatus.Pending && e.Status != BuildStatus.Ignored)
        {
            sb.Append("   →   Fechamento: ").Append(string.IsNullOrWhiteSpace(e.ClosingText) ? "—" : e.ClosingText.Replace("\r", "").Replace("\n", " · "));
            sb.Append("   →   Pastas: ").Append($"Local {StateText(e.LocalState)}, Cloud {StateText(e.CloudState)}");
        }
        var dests = new[] { e.LocalDest, e.CloudDest }.Where(d => d.Level != DestLevel.None).Select(d => d.Text).ToList();
        if (dests.Count > 0) sb.Append("   →   Destino: ").Append(string.Join(" · ", dests));
        sb.AppendLine();
        var blocker = Blocker(e);
        if (blocker.Length > 0) sb.Append("Situação: ").Append(blocker);
        return sb.ToString().TrimEnd();
    }

    private static string StateText(FolderState s) => s switch
    {
        FolderState.Closed => "fechada",
        FolderState.Open => "aberta",
        FolderState.Empty => "vazia",
        _ => "inexistente"
    };

    /// <summary>Estado da varredura para o cabecalho: "Verificado às 14:32 · próxima às 15:00 (em 28 min)".</summary>
    public static string ScanState(DateTime now, DateTime? lastRun, int minutes, bool running, bool monitors)
    {
        if (running) return "Verificando o SVN agora…";
        if (!monitors) return "Só acompanhando (outra máquina monitora)";
        if (lastRun is not { } last) return "Ainda não verificado nesta sessão";
        var next = ScanSchedule.Next(last, minutes);
        var wait = (int)Math.Ceiling((next - now).TotalMinutes);
        var tail = wait <= 0 ? "a qualquer momento" : wait == 1 ? "em 1 min" : $"em {wait} min";
        return $"Verificado às {last:HH:mm} · próxima às {next:HH:mm} ({tail})";
    }

    /// <summary>"N de M" para a lista; com tudo visivel, so "N".</summary>
    public static string Count(int shown, int total) => shown == total ? $"{shown:N0} na lista" : $"{shown:N0} de {total:N0}";

    /// <summary>A linha foi detectada ha menos de <paramref name="minutes"/> minutos nesta sessao (destaque "novo").</summary>
    public static bool IsNew(DateTime? detectedAt, DateTime now, int minutes = 5) =>
        detectedAt is { } d && now >= d && (now - d).TotalMinutes < minutes;
}
