using DdlCore = global::DdlMonitor;
using Microsoft.Extensions.Logging.Abstractions;
using MonitorSVN.Models;

namespace MonitorSVN.Services;

/// <summary>Resultado de uma conferencia. <see cref="Subject"/> nulo = nada de novo para avisar.</summary>
public sealed record DdlWatchOutcome(string? Subject, string Text, string? ReportPath, IReadOnlyList<string> Problems);

/// <summary>
/// Liga o DdlMonitor ao Monitor SVN: usa as pastas do SVN, o MySQL e o Diario ja configurados e, a cada varredura, avisa
/// em quais bancos modelo o script DDL de um req ainda precisa ser aplicado. So le (svn log e SELECT).
/// </summary>
public static class DdlWatch
{
    /// <summary>Pasta de trabalho (scripts, estado, relatorios) dentro da pasta de dados do Monitor SVN.</summary>
    public static string WorkFolder(string dataFolder) => Path.Combine(dataFolder, "DdlMonitor");

    public static bool IsReady(AppSettings s) =>
        s.DdlWatchEnabled && s.Directories.Count > 0 &&
        !string.IsNullOrWhiteSpace(s.MySqlHost) && !string.IsNullOrWhiteSpace(s.MySqlUser) &&
        !string.IsNullOrWhiteSpace(s.SvnUrl);

    /// <summary>URL completa de cada diretorio monitorado (SvnUrl + caminho), sem barra no fim.</summary>
    public static List<string> FolderUrls(AppSettings s) =>
        s.Directories.Select(d => s.SvnUrl.Trim().TrimEnd('/') + SvnLogParser.NormalizeDir(d, s.SvnUrl).TrimEnd('/')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static DdlCore.Configuration.DdlMonitorOptions BuildOptions(AppSettings s, string dataFolder)
    {
        var work = WorkFolder(dataFolder);
        var o = new DdlCore.Configuration.DdlMonitorOptions
        {
            ScriptsFolder = Path.Combine(work, "scripts"),
            ReportsFolder = Path.Combine(work, "reports"),
            StatePath = Path.Combine(work, "state.json"),
            DefaultLookbackDays = MonitorService.CatchUpDays,
        };
        o.Svn.Executable = string.IsNullOrWhiteSpace(s.SvnExecutable) ? "svn" : s.SvnExecutable;
        o.Svn.Folders = FolderUrls(s);
        o.Mysql.Host = s.MySqlHost.Trim();
        o.Mysql.Port = s.MySqlPort;
        o.Mysql.User = s.MySqlUser.Trim();
        o.Mysql.Password = s.MySqlPassword;
        o.Diario.Enabled = !string.IsNullOrWhiteSpace(s.DiarioHost) && !string.IsNullOrWhiteSpace(s.DiarioUser);
        o.Diario.Host = s.DiarioHost.Trim();
        o.Diario.Port = s.DiarioPort;
        o.Diario.Database = s.DiarioDatabase.Trim();
        o.Diario.User = s.DiarioUser.Trim();
        o.Diario.Password = s.DiarioPassword;
        return o;
    }

    public static async Task<DdlWatchOutcome> RunAsync(AppSettings s, string dataFolder, CancellationToken ct)
    {
        var o = BuildOptions(s, dataFolder);
        DdlCore.Scripts.ScriptFolderInitializer.EnsureFolder(o.ScriptsFolder);

        List<string> available;
        try { available = await MySqlSchema.ListDatabasesAsync(o.Mysql.Host, o.Mysql.Port, o.Mysql.User, o.Mysql.Password, ct); }
        catch (MySqlConnector.MySqlException ex)
        {
            return new DdlWatchOutcome(null, "", null, [$"nao foi possivel listar os bancos do MySQL {o.Mysql.Host}:{o.Mysql.Port}: {ex.Message}"]);
        }

        var folderSource = new DdlCore.Scripts.FolderDdlSource(o.ScriptsFolder);
        DdlCore.Scripts.IDdlSource source = o.Diario.Enabled
            ? new DdlCore.Scripts.CompositeDdlSource(folderSource, new DdlCore.Scripts.DiarioDdlSource(o.Diario))
            : folderSource;
        var runner = new DdlCore.Analysis.MonitorRunner(
            o,
            new DdlCore.Svn.SvnCliClient(o.Svn, new DdlCore.Svn.ProcessRunner()),
            source,
            new DdlCore.Database.MySqlSchemaInspector(o.Mysql),
            new DdlCore.Database.ConventionDatabaseResolver(new DdlCore.Database.VersionDatabaseMapper([]), available),
            new DdlCore.State.JsonStateStore(o.StatePath),
            NullLogger<DdlCore.Analysis.MonitorRunner>.Instance);

        DdlCore.Analysis.RunResult result;
        try { result = await runner.RunAsync(false, folderSource.FolderWarnings(), ct); }
        catch (DdlCore.State.StateException ex) { return new DdlWatchOutcome(null, "", null, [ex.Message]); }

        // erros (svn, banco modelo, Diario) viram avisos do monitor; o resto so vira aviso se ha algo novo a dizer
        var problems = result.Errors.ToList();
        if (!result.HasContent || (result.Rows.Count == 0 && result.NoScript.Count == 0))
            return new DdlWatchOutcome(null, "", null, problems);

        var report = DdlCore.Reporting.ReportWriter.Write(o.ReportsFolder, result).Txt;
        var (subject, text) = Summarize(result, report, o.ScriptsFolder);
        return new DdlWatchOutcome(subject, text, report, problems);
    }

    /// <summary>Assunto curto (bandeja, titulo do e-mail) e texto completo do aviso.</summary>
    public static (string? Subject, string Text) Summarize(DdlCore.Analysis.RunResult r, string reportPath, string scriptsFolder)
    {
        var notices = DdlCore.Reporting.ReportFormatter.Notices(r);
        if (notices.Count == 0 && r.NoScript.Count == 0) return (null, "");

        var parts = new List<string>();
        if (notices.Count > 0) parts.Add($"{notices.Count} req(s) com script DDL a aplicar");
        if (r.NoScript.Count > 0) parts.Add($"{r.NoScript.Count} req(s) sem script cadastrado");
        var subject = string.Join("; ", parts);

        var sb = new System.Text.StringBuilder();
        foreach (var n in notices) sb.AppendLine(n);
        if (r.NoScript.Count > 0)
        {
            if (notices.Count > 0) sb.AppendLine();
            sb.AppendLine("Reqs sem script cadastrado (cole o DDL do Diário em " + scriptsFolder + "): " +
                          string.Join(", ", r.NoScript.Select(n => n.Req)));
        }
        if (r.Warnings.Count > 0)
        {
            sb.AppendLine().AppendLine("Avisos:");
            foreach (var w in r.Warnings.Take(5)) sb.AppendLine("- " + w);
            if (r.Warnings.Count > 5) sb.AppendLine($"- ... e mais {r.Warnings.Count - 5} (veja o relatório)");
        }
        sb.AppendLine().Append("Relatório completo: ").Append(reportPath);
        return (subject, sb.ToString());
    }
}
