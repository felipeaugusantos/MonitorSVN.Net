using MonitorSVN.Models;

namespace MonitorSVN.Services;

/// <summary>Retrato das configuracoes para comparar antes/depois e gravar no log o que mudou.</summary>
public sealed class SettingsSnapshot
{
    public Dictionary<string, string> Scalars { get; } = new();
    public Dictionary<string, List<string>> Lists { get; } = new();
}

/// <summary>
/// Registro de auditoria das configuracoes: diz o que o operador alterou, sem nunca gravar senha, webhook ou chave no log
/// (segredos aparecem so como "alterada").
/// </summary>
public static class SettingsAudit
{
    private const int MaxValue = 80;

    private static readonly HashSet<string> Secrets = new()
    {
        "Senha do Jenkins", "Senha SMTP", "Webhook do Google Chat"
    };

    public static SettingsSnapshot Snapshot(AppSettings s)
    {
        var snap = new SettingsSnapshot();
        void Add(string name, object? value) => snap.Scalars[name] = value switch
        {
            bool b => b ? "sim" : "nao",
            null => "",
            _ => value.ToString() ?? ""
        };

        Add("URL do repositorio SVN", s.SvnUrl);
        Add("URL raiz do Jenkins", s.JenkinsUrl);
        Add("URL de disparo do build", s.BuildUrlTemplate);
        Add("Usuario do Jenkins", s.JenkinsUser);
        Add("Senha do Jenkins", s.Password);
        Add("Lembrar credenciais", s.RememberCredentials);
        Add("Pasta raiz de geracao", s.GenerationRoot);
        Add("Pasta de controle", s.ControlFolder);
        Add("Fechar automaticamente", s.AutoClose);
        Add("Aviso de build demorando (min)", s.SlowAfterMinutes);
        Add("Tema", string.IsNullOrEmpty(s.Theme) ? "(do Windows)" : s.Theme);

        Add("Aviso por e-mail ativo", s.EmailEnabled);
        Add("Servidor SMTP", s.SmtpHost);
        Add("Porta SMTP", s.SmtpPort);
        Add("SMTP com SSL/TLS", s.SmtpSsl);
        Add("Usuario SMTP", s.SmtpUser);
        Add("Senha SMTP", s.SmtpPassword);
        Add("Remetente", s.EmailFrom);
        Add("Destinatarios", s.EmailTo);
        Add("Mensagem do e-mail", string.IsNullOrWhiteSpace(s.EmailLineTemplate) ? "(padrao)" : s.EmailLineTemplate);

        Add("Aviso no Google Chat ativo", s.ChatEnabled);
        Add("Webhook do Google Chat", s.ChatWebhook);
        Add("Mensagem do Chat", string.IsNullOrWhiteSpace(s.ChatLineTemplate) ? "(padrao)" : s.ChatLineTemplate);
        Add("Avisar versao gerada com sucesso", s.NotifySuccess);

        snap.Lists["Diretorios monitorados"] = s.Directories.ToList();
        snap.Lists["Usuarios ignorados"] = s.IgnoredUsers.ToList();
        snap.Lists["Destinos de copia"] = s.ExtraCopyTargets.ToList();
        snap.Lists["Copias ignoradas"] = s.IgnoredCopies.ToList();
        snap.Lists["Regras de versao"] = s.Rules
            .Select(r => $"{(r.Pattern.Length == 0 ? "(padrao)" : r.Pattern)} -> {r.TemplateJob} ({r.FileVersion}{(string.IsNullOrEmpty(r.ProductVersion) ? "" : "/" + r.ProductVersion)})")
            .ToList();
        return snap;
    }

    /// <summary>Uma linha por mudanca. Lista vazia = nada mudou.</summary>
    public static List<string> Changes(SettingsSnapshot before, SettingsSnapshot after)
    {
        var lines = new List<string>();

        foreach (var (name, now) in after.Scalars)
        {
            if (!before.Scalars.TryGetValue(name, out var old) || string.Equals(old, now, StringComparison.Ordinal)) continue;
            lines.Add(Secrets.Contains(name)
                ? $"{name}: {(now.Length == 0 ? "removida" : "alterada")}"
                : $"{name}: '{Cut(old)}' -> '{Cut(now)}'");
        }

        foreach (var (name, now) in after.Lists)
        {
            before.Lists.TryGetValue(name, out var old);
            old ??= new List<string>();
            foreach (var item in now.Except(old, StringComparer.Ordinal)) lines.Add($"{name}: incluido '{Cut(item)}'");
            foreach (var item in old.Except(now, StringComparer.Ordinal)) lines.Add($"{name}: removido '{Cut(item)}'");
        }
        return lines;
    }

    /// <summary>Resumo de uma linha das configuracoes em vigor, gravado ao abrir o app. Sem segredos.</summary>
    public static string Summary(AppSettings s) =>
        $"Configuracao em vigor: {s.Directories.Count} diretorio(s); {s.IgnoredUsers.Count} usuario(s) ignorado(s); " +
        $"Jenkins={HostOf(s.JenkinsUrl)}; pasta de geracao={s.GenerationRoot}; " +
        $"pasta de controle={(string.IsNullOrWhiteSpace(s.ControlFolder) ? "(desligada)" : s.ControlFolder)}; " +
        $"fechamento automatico={(s.AutoClose ? "sim" : "nao")}; build demorando={s.SlowAfterMinutes} min; " +
        $"aviso e-mail={(s.EmailEnabled ? "sim" : "nao")}; aviso Chat={(s.ChatEnabled ? "sim" : "nao")}; " +
        $"aviso de sucesso={(s.NotifySuccess ? "sim" : "nao")}; maquina={Environment.MachineName}.";

    private static string HostOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Authority : "(invalida)";

    // usuario:senha@ e token=/key=/password= dentro de enderecos nao vao ao log
    private static readonly System.Text.RegularExpressions.Regex UserInfo = new(@"(://)[^/@\s]+@", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex QuerySecret =
        new(@"(?i)\b(token|key|password|senha|pwd)=[^&\s]+", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static string Cut(string text)
    {
        var one = QuerySecret.Replace(UserInfo.Replace(text.ReplaceLineEndings(" "), "$1***@"), "$1=***");
        return one.Length <= MaxValue ? one : one[..MaxValue] + "…";
    }
}
