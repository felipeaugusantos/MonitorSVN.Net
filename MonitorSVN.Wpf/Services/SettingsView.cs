using System.Globalization;
using System.Text;

namespace MonitorSVN.Services;

/// <summary>Secoes da aba Configuracoes (ordem do indice lateral).</summary>
public enum SettingsSection { Svn, Jenkins, Pastas, Tempos, Copia, Ddl }

/// <summary>Valores digitados na aba (so texto/listas; a senha entra so para comparar, nunca e exibida nem gravada daqui).</summary>
public sealed record SettingsForm(
    string SvnUrl, IReadOnlyList<string> Dirs, IReadOnlyList<string> IgnoredUsers,
    string User, string Password, bool Remember, string BuildUrl, string JenkinsUrl,
    string Root, string Control, string Update,
    string ScanMinutes, string SlowMinutes, bool AutoClose,
    IReadOnlyList<string> ExtraTargets, IReadOnlyList<string> IgnoredCopies, bool DdlWatch);

/// <summary>Logica pura da aba Configuracoes: alterado/nao salvo, busca, resumo dos testes, listas e horarios.</summary>
public static class SettingsView
{
    public static readonly SettingsSection[] Sections = Enum.GetValues<SettingsSection>();

    public static string Title(SettingsSection s) => s switch
    {
        SettingsSection.Svn => "Repositório SVN",
        SettingsSection.Jenkins => "Jenkins",
        SettingsSection.Pastas => "Pastas",
        SettingsSection.Tempos => "Tempos e automação",
        SettingsSection.Copia => "Cópia",
        _ => "Scripts DDL",
    };

    /// <summary>Palavras que a busca reconhece em cada secao (rotulos, dicas e sinonimos).</summary>
    public static string Keywords(SettingsSection s) => s switch
    {
        SettingsSection.Svn => "repositório svn url endereço diretórios versões monitoradas usuários ignorados commits build",
        SettingsSection.Jenkins => "jenkins usuário senha token api lembrar credenciais url build job",
        SettingsSection.Pastas => "pastas pasta raiz geração controle operadores rede compartilhada atualização exe local cloud",
        SettingsSection.Tempos => "tempos automação varredura verificar minutos intervalo build demorado aviso lento fechar automaticamente fechamento bat",
        SettingsSection.Copia => "cópia copiar destinos extras rede ignorar regras versão mazza",
        _ => "scripts ddl requisitos mysql diário banco modelo conferir varredura testar",
    };

    /// <summary>Busca sem diferenciar maiusculas nem acentos; todas as palavras digitadas precisam aparecer.</summary>
    public static bool Matches(string? query, string text)
    {
        var words = Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return true;
        var hay = Fold(text);
        return words.All(hay.Contains);
    }

    public static bool SectionMatches(SettingsSection s, string? query) => Matches(query, Title(s) + " " + Keywords(s));

    private static string Fold(string? s)
    {
        var d = (s ?? "").Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString();
    }

    // ------------------------------------------------------------ alterado / nao salvo

    /// <summary>Assinatura dos valores de uma secao (comparar com a do ultimo salvamento diz se mudou).</summary>
    public static string Signature(SettingsSection s, SettingsForm f)
    {
        static string J(IEnumerable<string> l) => string.Join("\u001f", l);
        return s switch
        {
            SettingsSection.Svn => $"{f.SvnUrl.Trim()}\u001e{J(f.Dirs)}\u001e{J(f.IgnoredUsers)}",
            SettingsSection.Jenkins => $"{f.User.Trim()}\u001e{f.Password}\u001e{f.Remember}\u001e{f.BuildUrl.Trim()}\u001e{f.JenkinsUrl.Trim()}",
            SettingsSection.Pastas => $"{f.Root.Trim()}\u001e{f.Control.Trim()}\u001e{f.Update.Trim()}",
            SettingsSection.Tempos => $"{f.ScanMinutes.Trim()}\u001e{f.SlowMinutes.Trim()}\u001e{f.AutoClose}",
            SettingsSection.Copia => $"{J(f.ExtraTargets)}\u001e{J(f.IgnoredCopies)}",
            _ => f.DdlWatch.ToString(),
        };
    }

    public static IReadOnlyList<SettingsSection> ChangedSections(SettingsForm baseline, SettingsForm now) =>
        Sections.Where(s => Signature(s, baseline) != Signature(s, now)).ToList();

    public static string StateText(int changedSections, int invalidFields) =>
        invalidFields > 0 ? $"⚠ {invalidFields} {(invalidFields == 1 ? "campo precisa" : "campos precisam")} de correção"
        : changedSections == 0 ? "Tudo salvo"
        : changedSections == 1 ? "Alterações não salvas (1 seção)"
        : $"Alterações não salvas ({changedSections} seções)";

    // ------------------------------------------------------------ testes

    public sealed record TestOutcome(string Name, SettingsSection Section, bool? Ok);

    /// <summary>"4 de 5 OK; Jenkins falhou" (ou "Nenhum teste feito ainda").</summary>
    public static string HealthSummary(IReadOnlyList<TestOutcome> results)
    {
        var done = results.Where(r => r.Ok.HasValue).ToList();
        if (done.Count == 0) return "Nenhum teste feito ainda.";
        var ok = done.Count(r => r.Ok == true);
        var failed = done.Where(r => r.Ok == false).Select(r => r.Name).ToList();
        var text = $"{ok} de {done.Count} OK";
        if (failed.Count == 0) return text + ".";
        return text + "; " + JoinNames(failed) + (failed.Count == 1 ? " falhou." : " falharam.");
    }

    public static SettingsSection? FirstFailed(IReadOnlyList<TestOutcome> results) =>
        results.FirstOrDefault(r => r.Ok == false)?.Section;

    private static string JoinNames(IReadOnlyList<string> n) =>
        n.Count == 1 ? n[0] : string.Join(", ", n.Take(n.Count - 1)) + " e " + n[^1];

    /// <summary>"✓ Conectado · 14:32 · 230 ms".</summary>
    public static string BadgeText(string head, DateTime testedAt, TimeSpan elapsed)
    {
        var ms = elapsed.TotalMilliseconds;
        var t = ms < 1000 ? $"{Math.Max(1, (int)ms)} ms" : $"{elapsed.TotalSeconds:0.0} s";
        return $"{head} · {testedAt:HH:mm} · {t}";
    }

    public const string StaleBadge = "Alterado desde o teste";

    // ------------------------------------------------------------ listas

    /// <summary>"3 diretórios" / "1 diretório" / "nenhum diretório".</summary>
    public static string CountText(int n, string singular, string plural) =>
        n == 0 ? "nenhum " + singular : n == 1 ? "1 " + singular : $"{n} {plural}";

    /// <summary>Separa o que foi colado/digitado em varios itens (uma linha ou ';' por item), sem vazios.</summary>
    public static List<string> SplitItems(string? text) =>
        (text ?? "").Split(['\r', '\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    public static bool IsDuplicate(IEnumerable<string> list, string item) =>
        list.Any(x => string.Equals(x.Trim(), item.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>"2 de 3 acessíveis" e os que faltam (para a lista de destinos de copia).</summary>
    public static string ReachText(int ok, int total, IReadOnlyList<string> unreachable)
    {
        if (total == 0) return "";
        if (unreachable.Count == 0) return $"✓ {(total == 1 ? "A pasta está acessível" : $"As {total} pastas estão acessíveis")}.";
        return $"⚠ {ok} de {total} acessíveis. Sem acesso: {string.Join("; ", unreachable)}";
    }

    // ------------------------------------------------------------ horarios

    /// <summary>Proximas varreduras (horarios do relogio) para o intervalo digitado; vazio se o valor for invalido.</summary>
    public static string NextScans(string? minutesText, DateTime now, int count = 3)
    {
        if (SettingsValidation.Minutes(minutesText) is not null) return "";
        var m = int.Parse(minutesText!.Trim(), CultureInfo.InvariantCulture);
        var times = new List<DateTime>();
        var t = now;
        for (var i = 0; i < count; i++)
        {
            t = ScanSchedule.Next(t, m);
            times.Add(t);
        }
        var sameDay = times.All(x => x.Date == now.Date);
        return "Próximas verificações: " + string.Join(", ", times.Select(x => sameDay ? $"{x:HH:mm}" : $"{x:dd/MM HH:mm}"));
    }

    // ------------------------------------------------------------ DDL (somente leitura, sem senhas)

    /// <summary>Resumo do que esta configurado para o MySQL e o Diario; nunca inclui senha.</summary>
    public static string DdlSummary(string mysqlHost, int mysqlPort, string mysqlDb, string diarioHost, int diarioPort, string diarioDb, string diarioVersion)
    {
        var my = string.IsNullOrWhiteSpace(mysqlHost) ? "MySQL: não configurado" : $"MySQL: {mysqlHost.Trim()}:{mysqlPort}" + (string.IsNullOrWhiteSpace(mysqlDb) ? "" : $" / {mysqlDb.Trim()}");
        var di = string.IsNullOrWhiteSpace(diarioHost) ? "Diário: não configurado" : $"Diário: {diarioHost.Trim()}:{diarioPort}" + (string.IsNullOrWhiteSpace(diarioDb) ? "" : $" / {diarioDb.Trim()}");
        if (!string.IsNullOrWhiteSpace(diarioVersion)) di += $" (versão {diarioVersion.Trim()})";
        return my + "\n" + di;
    }
}
