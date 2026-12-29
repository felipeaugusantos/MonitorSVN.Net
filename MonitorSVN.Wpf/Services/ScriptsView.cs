using System.Text;
using System.Text.RegularExpressions;

namespace MonitorSVN.Services;

public enum NextAction { PickVersions, Scan, Generate, MarkRun }

/// <summary>Etapa atual do fluxo e o que o botao de proximo passo faz.</summary>
public sealed record StepInfo(int Index, string Text, NextAction Action);

/// <summary>Regras da tela Scripts a rodar que nao dependem de WPF: etapas, versoes, contagens e texto de conferencia. So texto e contas: nada toca em banco.</summary>
public static class ScriptsView
{
    public static readonly string[] Steps = { "Versões", "Banco", "Varrer", "Revisar", "Gerar .sql" };

    /// <summary>Etapa em que o usuario esta e o botao de proximo passo (Varrer / Gerar .sql único (N) / Marcar como rodados).</summary>
    public static StepInfo Next(int checkedVersions, bool dbConfigured, bool scanned, int toRun, bool generatedPending)
    {
        if (!scanned)
        {
            if (checkedVersions == 0) return new StepInfo(0, "Marcar versões", NextAction.PickVersions);
            return new StepInfo(dbConfigured ? 2 : 1, "Varrer", NextAction.Scan);
        }
        if (generatedPending) return new StepInfo(4, "Marcar como rodados", NextAction.MarkRun);
        if (toRun > 0) return new StepInfo(3, $"Gerar .sql único ({toRun:N0})", NextAction.Generate);
        return new StepInfo(3, "Varrer de novo", NextAction.Scan);
    }

    /// <summary>Versoes da mais nova para a mais antiga, comparando os numeros (48.2.30.72 antes de 48.2.9).</summary>
    public static List<string> OrderVersions(IEnumerable<string> names)
    {
        static long[] Nums(string s) => Regex.Matches(s, @"\d+").Select(m => long.TryParse(m.Value, out var n) ? n : long.MaxValue).ToArray();
        var list = names.ToList();
        list.Sort((a, b) =>
        {
            var x = Nums(a); var y = Nums(b);
            for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
                if (x[i] != y[i]) return y[i].CompareTo(x[i]);
            return x.Length != y.Length ? y.Length.CompareTo(x.Length) : string.Compare(b, a, StringComparison.OrdinalIgnoreCase);
        });
        return list;
    }

    public static bool VersionMatches(string name, string query) =>
        query.Trim().Length == 0 || name.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase);

    public static string VersionCounter(int marked, int total) => $"{marked:N0} de {total:N0} marcada(s)";

    /// <summary>Quantos comandos o script ainda tem para rodar (faltam + os que nao da para conferir).</summary>
    public static int PendingCommands(ScriptRow r) =>
        r.Duplicate || r.RunMark is not null ? 0 : r.Check?.Commands.Count(c => c.PendingMissing || c.PendingUnverifiable) ?? 0;

    public static string CardSummary(int scripts, int commands) =>
        $"{scripts:N0} script{(scripts == 1 ? "" : "s")} · {commands:N0} comando{(commands == 1 ? "" : "s")}";

    /// <summary>Comandos do script que entram no .sql: os que faltam e, se pedido, os que nao da para conferir.</summary>
    public static List<CheckedCommand> ToRun(ScriptCheck check, bool includeUnverifiable) =>
        check.Commands.Where(c => c.PendingMissing || (includeUnverifiable && c.PendingUnverifiable)).ToList();

    /// <summary>Aba Conferencia: so o que difere ou nao existe, no formato "esperado x encontrado".</summary>
    public static string ConferenceText(ScriptCheck check)
    {
        var sb = new StringBuilder();
        foreach (var c in check.Commands.Where(c => c.State is CmdState.Diverges or CmdState.Missing && c.RepeatedOf is null))
        {
            sb.Append($"[{c.StateText}] {c.Cmd.Preview}\r\n");
            if (c.TableAbsent) sb.Append($"    Tabela ausente no banco: {c.Cmd.Table}\r\n");
            else if (c.Expected.Length > 0 || c.Actual.Length > 0)
                sb.Append($"    Esperado: {c.Expected}\r\n    Encontrado: {(c.Actual.Length > 0 ? c.Actual : "(não existe)")}\r\n");
            if (c.DivergenceKind.Length > 0) sb.Append($"    Tipo da divergência: {c.DivergenceKind}\r\n");
            if (c.Detail.Length > 0) sb.Append($"    {c.Detail}\r\n");
            sb.Append("\r\n");
        }
        return sb.Length == 0 ? "Nada diverge nem falta neste script em relação ao banco." : sb.ToString().TrimEnd() + "\r\n";
    }

    public static string Elapsed(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";

    private static readonly Regex DangerRx = new(@"\b(DROP\s+(TABLE|COLUMN|DATABASE)|TRUNCATE|DELETE\s+FROM)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Contagem do texto que seria gravado: comandos (linhas que terminam em ;) e quantos apagam dados (DROP, TRUNCATE, DELETE).</summary>
    public static (int Commands, int Destructive) PreviewStats(string sql)
    {
        var cmds = 0; var danger = 0;
        foreach (var raw in sql.Split('\n'))
        {
            var l = raw.Trim();
            if (l.Length == 0 || l.StartsWith("--") || l.StartsWith('#')) continue;
            if (l.EndsWith(';')) cmds++;
            if (DangerRx.IsMatch(l)) danger++;
        }
        return (cmds, danger);
    }

    public static string PreviewTitle(string? db, int commands, int destructive) =>
        $"{db ?? "sem banco"} · {commands:N0} comando(s)" + (destructive > 0 ? $" · ⚠ {destructive:N0} destrutivo(s)" : "");

    public static string UndoText(int scripts) => $"{scripts:N0} script(s) marcado(s) como rodados.";

    public static string HelpText() =>
        "F5 — Varrer\r\nCtrl+G — Gerar .sql único (mostra na tela antes de gravar)\r\nCtrl+Shift+C — Copiar os comandos dos scripts selecionados\r\n" +
        "Enter — Abrir o script selecionado\r\nCtrl+F — Buscar na tabela (operadores: tabela:PEDIDO, situação:divergente, banco:…, versão:…, texto:DROP + Enter)\r\nCtrl+clique / Shift+clique — selecionar vários scripts\r\n\r\n" +
        "Nada aqui roda comando no banco: o app só lê a estrutura e gera texto para você rodar no Workbench. \"Marcar como rodados\" é só um registro neste computador.";
}
