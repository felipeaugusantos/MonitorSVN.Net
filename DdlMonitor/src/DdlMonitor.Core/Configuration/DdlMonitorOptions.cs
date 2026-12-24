using Microsoft.Extensions.Configuration;

namespace DdlMonitor.Configuration;

public sealed class SvnOptions
{
    public string Executable { get; set; } = "svn";
    public string Username { get; set; } = "";
    /// <summary>Opcional. Prefira a variavel DDLMONITOR_Svn__Password; nunca grave no repositorio.</summary>
    public string Password { get; set; } = "";
    /// <summary>URLs das pastas de versao monitoradas.</summary>
    public List<string> Folders { get; set; } = [];
}

public sealed class VersionMapEntry
{
    /// <summary>Prefixo da versao (ex.: 379.48.2.30.74.150.100). Casa por segmentos; o prefixo mais longo vence.</summary>
    public string Prefix { get; set; } = "";
    public string Database { get; set; } = "";
}

public sealed class MySqlOptions
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 3306;
    public string User { get; set; } = "";
    /// <summary>Somente por variavel de ambiente: DDLMONITOR_Mysql__Password.</summary>
    public string Password { get; set; } = "";
}

public sealed class DiarioOptions
{
    public bool Enabled { get; set; }
    public string Host { get; set; } = "";
    public int Port { get; set; } = 3306;
    public string Database { get; set; } = "diariomsql";
    public string User { get; set; } = "";
    /// <summary>Somente por variavel de ambiente: DDLMONITOR_Diario__Password.</summary>
    public string Password { get; set; } = "";
}

public sealed class SmtpOptions
{
    public bool Enabled { get; set; }
    public string Host { get; set; } = "";
    public int Port { get; set; } = 25;
    public string From { get; set; } = "";
    /// <summary>Um ou mais destinatarios separados por ; ou ,</summary>
    public string To { get; set; } = "";
    public bool UseSsl { get; set; }
    public string User { get; set; } = "";
    /// <summary>Somente por variavel de ambiente: DDLMONITOR_Smtp__Password.</summary>
    public string Password { get; set; } = "";
}

public sealed class DdlMonitorOptions
{
    public SvnOptions Svn { get; set; } = new();
    public List<VersionMapEntry> VersionMap { get; set; } = [];
    public MySqlOptions Mysql { get; set; } = new();
    public DiarioOptions Diario { get; set; } = new();
    public SmtpOptions Smtp { get; set; } = new();
    public string ScriptsFolder { get; set; } = "./scripts";
    public string ReportsFolder { get; set; } = "./reports";
    public string StatePath { get; set; } = "./state.json";
    /// <summary>yyyy-MM-dd. Vazio: usa DefaultLookbackDays. So vale na primeira execucao (sem state.json).</summary>
    public string StartDate { get; set; } = "";
    public int DefaultLookbackDays { get; set; } = 30;
    /// <summary>Dias que um req que o Diario disse nao ter DDL continua sendo reconferido em silencio (o DDL pode ser cadastrado depois do commit).</summary>
    public int NoDdlGraceDays { get; set; } = 14;
    /// <summary>Varreduras seguidas com a fonte do script falhando antes de avisar (falha de rede passageira nao incomoda).</summary>
    public int SourceFailureTolerance { get; set; } = 3;

    public static DdlMonitorOptions Load(string? basePath = null)
    {
        basePath ??= File.Exists(Path.Combine(Directory.GetCurrentDirectory(), "appsettings.json"))
            ? Directory.GetCurrentDirectory()
            : AppContext.BaseDirectory;
        var cfg = new ConfigurationBuilder()
            .SetBasePath(basePath)
            .AddJsonFile("appsettings.json", optional: true)
            .AddEnvironmentVariables("DDLMONITOR_")
            .Build();
        return cfg.Get<DdlMonitorOptions>() ?? new DdlMonitorOptions();
    }

    /// <summary>Data a partir da qual buscar commits quando nao ha estado. Data invalida e erro de configuracao.</summary>
    public DateOnly ResolveStartDate(DateOnly today)
    {
        if (string.IsNullOrWhiteSpace(StartDate)) return today.AddDays(-Math.Max(1, DefaultLookbackDays));
        if (DateOnly.TryParseExact(StartDate.Trim(), "yyyy-MM-dd", out var d)) return d;
        throw new InvalidOperationException($"StartDate invalida: '{StartDate}'. Use o formato AAAA-MM-DD.");
    }

    public IReadOnlyList<string> Validate()
    {
        var e = new List<string>();
        if (Svn.Folders.Count == 0) e.Add("Svn.Folders: nenhuma pasta monitorada.");
        if (string.IsNullOrWhiteSpace(Svn.Executable)) e.Add("Svn.Executable vazio.");
        foreach (var m in VersionMap.Where(m => string.IsNullOrWhiteSpace(m.Prefix) || string.IsNullOrWhiteSpace(m.Database)))
            e.Add($"VersionMap com prefixo ou banco vazio ('{m.Prefix}' -> '{m.Database}').");
        if (Diario.Enabled && (string.IsNullOrWhiteSpace(Diario.Host) || string.IsNullOrWhiteSpace(Diario.User)))
            e.Add("Diario.Enabled=true exige Diario.Host e Diario.User (a senha vem de DDLMONITOR_Diario__Password).");
        return e;
    }
}
