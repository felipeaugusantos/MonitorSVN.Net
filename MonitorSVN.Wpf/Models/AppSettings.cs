using System.Text.Json.Serialization;

namespace MonitorSVN.Models;

/// <summary>
/// Regra que escolhe o job-modelo do Jenkins e as versoes de arquivo conforme o nome da versao.
/// Substitui o bloco de if/else fixo de pCadastraTarefa do app Delphi.
/// </summary>
public sealed class VersionRule
{
    /// <summary>Trecho que o nome da versao deve conter. Vazio = regra padrao (casa com tudo).</summary>
    public string Pattern { get; set; } = "";
    public string TemplateJob { get; set; } = "";
    public string FileVersion { get; set; } = "";
    /// <summary>Se vazio, usa o nome da versao sem os 7 primeiros caracteres (ex.: 379.48.2.30.74.150 vira 2.30.74.150).</summary>
    public string? ProductVersion { get; set; }
}

public sealed class AppSettings
{
    public string SvnUrl { get; set; } = "svn://servidor.exemplo.com.br";
    public string SvnExecutable { get; set; } = "svn";
    public List<string> Directories { get; set; } = new();
    public List<string> IgnoredUsers { get; set; } = new();

    public string JenkinsUrl { get; set; } = "http://jenkins.exemplo/";
    public string BuildUrlTemplate { get; set; } = "http://jenkins.exemplo/job/%token%/build?token=%token%";
    public string JenkinsUser { get; set; } = "";
    public bool RememberCredentials { get; set; } = true;
    public string GenerationRoot { get; set; } = @"C:\MonitorSVN";

    /// <summary>
    /// Pasta de rede compartilhada entre os operadores (ex.: \\citel-fileserve\Modem\_CONTROLE_VARREDURA). So uma
    /// instancia por vez monitora o SVN/Jenkins; as outras ficam em somente leitura. Vazio = desligado.
    /// </summary>
    public string ControlFolder { get; set; } = "";

    /// <summary>Pasta onde fica o MonitorSVN.exe novo. Se la houver versao mais nova, o app avisa (nao atualiza sozinho).</summary>
    public string UpdateFolder { get; set; } = "";

    /// <summary>Tamanho da interface (1.0 = 100%). Ctrl++ / Ctrl+- / Ctrl+0 na janela principal.</summary>
    public double UiScale { get; set; } = 1.0;

    /// <summary>Ao gerar uma versao, inicia o fechamento sozinho e, ao terminar, pergunta se quer copiar.</summary>
    public bool AutoClose { get; set; }

    /// <summary>Pastas de destino da copia alem das padrao (CopyRules.DefaultTargetRoots).</summary>
    public List<string> ExtraCopyTargets { get; set; } = new();

    /// <summary>Regras "trecho = rotulo" (ex.: "74.150.100 = Mazza", "40.05 = Cópia específica") que so avisam na janela Copiar.</summary>
    public List<string> IgnoredCopies { get; set; } = new();

    /// <summary>"Light", "Dark" ou vazio (segue o tema do Windows).</summary>
    public string Theme { get; set; } = "";

    /// <summary>Minutos de build "Em andamento" a partir dos quais o app avisa que esta demorando.</summary>
    public int SlowAfterMinutes { get; set; } = 60;

    /// <summary>Pasta que tem uma subpasta por versao, com os scripts .sql (tela Consultas > Scripts a rodar).</summary>
    public string ScriptsRoot { get; set; } = "";
    /// <summary>Pastas de versao (abaixo de ScriptsRoot) que entram na varredura.</summary>
    public List<string> ScriptsFolders { get; set; } = new();
    /// <summary>Subpasta de cada versao onde ficam os scripts. Vazio = a propria pasta da versao.</summary>
    public string ScriptsSubfolder { get; set; } = "SCRIPTS";

    /// <summary>Servidor MySQL do banco modelo (tela Scripts a rodar). So leitura da estrutura.</summary>
    public string MySqlHost { get; set; } = "";
    public int MySqlPort { get; set; } = 3306;
    public string MySqlUser { get; set; } = "";
    public string ProtectedMySqlPassword { get; set; } = "";
    [JsonIgnore] public string MySqlPassword { get; set; } = "";
    /// <summary>Banco escolhido para a comparacao. Vazio = nao compara.</summary>
    public string MySqlDatabase { get; set; } = "";

    /// <summary>Banco do Diario (requisitos e dicionario de DDL). So leitura.</summary>
    public string DiarioHost { get; set; } = "10.0.0.205";
    public int DiarioPort { get; set; } = 48658;
    public string DiarioDatabase { get; set; } = "diariomsql";
    public string DiarioUser { get; set; } = "";
    public string ProtectedDiarioPassword { get; set; } = "";
    [JsonIgnore] public string DiarioPassword { get; set; } = "";
    /// <summary>Ultima versao de DDL conferida (scrger.SCR_VERSAO).</summary>
    public string DiarioVersion { get; set; } = "";
    /// <summary>Banco escolhido para cada versao (nome da pasta -> banco), quando o usuario nao deixa no automatico.</summary>
    public Dictionary<string, string> ScriptsDatabases { get; set; } = new();
    /// <summary>Sugere o banco pelo nome da versao (48.2.30.72 -> BANCO_AUTCOM_379_48_02_30_72) quando ele existe no servidor.</summary>
    public bool ScriptsSuggestDatabase { get; set; } = true;
    /// <summary>Confere tambem NULL/NOT NULL e DEFAULT das colunas (opcional: gera mais divergencias).</summary>
    public bool ScriptsCompareNullDefault { get; set; }
    /// <summary>Confere INSERT/UPDATE/DELETE com SELECT no banco (so leitura).</summary>
    public bool ScriptsCheckData { get; set; } = true;
    /// <summary>Conjuntos de versoes salvos (Scripts a rodar): nome -> versao -> banco (vazio = automatico). Sem senhas.</summary>
    public Dictionary<string, Dictionary<string, string>> ScriptsSets { get; set; } = new();

    /// <summary>A cada varredura, confere nos bancos modelo se os scripts DDL dos reqs commitados ja foram aplicados (so leitura).</summary>
    public bool DdlWatchEnabled { get; set; } = true;

    /// <summary>De quantos em quantos minutos o SVN e consultado (alinhado ao relogio: 60 = hora cheia).</summary>
    public int ScanIntervalMinutes { get; set; } = 60;

    // ---- aviso por e-mail (mesmos alertas do balao da bandeja)
    public bool EmailEnabled { get; set; }
    public string SmtpHost { get; set; } = "";
    public int SmtpPort { get; set; } = 587;
    public bool SmtpSsl { get; set; } = true;
    public string SmtpUser { get; set; } = "";
    public string EmailFrom { get; set; } = "";
    /// <summary>Destinatarios separados por ponto e virgula ou virgula.</summary>
    public string EmailTo { get; set; } = "";
    public string ProtectedSmtpPassword { get; set; } = "";
    [JsonIgnore] public string SmtpPassword { get; set; } = "";

    // ---- aviso no Google Chat (webhook de entrada de um espaco)
    public bool ChatEnabled { get; set; }
    public string ProtectedChatWebhook { get; set; } = "";
    /// <summary>O endereco do webhook equivale a uma senha: so vai para o arquivo protegido.</summary>
    [JsonIgnore] public string ChatWebhook { get; set; } = "";

    /// <summary>Avisar tambem (balao, e-mail e Chat) quando uma versao for gerada com sucesso.</summary>
    public bool NotifySuccess { get; set; }

    /// <summary>Modelo da linha de cada aviso (ver AlertTemplate). Vazio = modelo padrao.</summary>
    public string EmailLineTemplate { get; set; } = "";
    public string ChatLineTemplate { get; set; } = "";

    /// <summary>Inicio da ultima varredura em que todos os diretorios foram lidos. A proxima consulta o SVN a partir desse dia.</summary>
    public DateTime? LastScan { get; set; }

    /// <summary>
    /// Maior revisao ja lida de cada diretorio (chave: URL base + diretorio). A proxima varredura consulta o SVN
    /// a partir dela; sem ela (primeira vez), usa o dia de LastScan.
    /// </summary>
    public Dictionary<string, long> LastRevisions { get; set; } = new();

    /// <summary>Senha do Jenkins protegida pelo DPAPI do Windows (somente este usuario le).</summary>
    public string ProtectedPassword { get; set; } = "";

    public List<VersionRule> Rules { get; set; } = DefaultRules();

    /// <summary>Senha em memoria; nunca vai para o arquivo em texto puro.</summary>
    [JsonIgnore] public string Password { get; set; } = "";

    public static List<VersionRule> DefaultRules() => new()
    {
        new() { Pattern = "379.48.2.30.72",     TemplateJob = "_72_Modelo",     FileVersion = "48.2.30.72" },
        new() { Pattern = "379.48.2.30.74.74",  TemplateJob = "_74_74_Modelo",  FileVersion = "48.2.30.74", ProductVersion = "2.30.74.74" },
        new() { Pattern = "379.48.2.30.74.111", TemplateJob = "_74_111_Modelo", FileVersion = "48.2.30.74", ProductVersion = "2.30.74.111" },
        new() { Pattern = "379.48.2.30.74.150", TemplateJob = "_74_Modelo",     FileVersion = "48.2.30.74", ProductVersion = "2.30.74.150" },
        new() { Pattern = "",                   TemplateJob = "_74_Modelo",     FileVersion = "48.2.30.74" },
    };
}
