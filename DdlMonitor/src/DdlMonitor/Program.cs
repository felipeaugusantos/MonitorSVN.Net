using System.Globalization;
using DdlMonitor.Analysis;
using DdlMonitor.Configuration;
using DdlMonitor.Database;
using DdlMonitor.Reporting;
using DdlMonitor.Scripts;
using DdlMonitor.State;
using DdlMonitor.Svn;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// Uso:
//   DdlMonitor [rodar] [--tudo]          confere os commits novos e gera o relatorio  (0 ok, 1 pendencias, 2 erro)
//   DdlMonitor novo <req> [descricao]    cria scripts/<req>.sql a partir do modelo
//   DdlMonitor reqs [AAAA-MM-DD]         lista os reqs dos commits, a versao/banco e se ha script (nao confere nem grava estado)
// O programa so le (svn log e SELECT). Nunca executa DDL.
try
{
    var options = DdlMonitorOptions.Load();
    var cmd = args.Length > 0 && !args[0].StartsWith('-') ? args[0].ToLowerInvariant() : "rodar";

    if (cmd == "novo")
    {
        if (args.Length < 2 || !int.TryParse(args[1], out var req) || req <= 0)
        {
            Console.Error.WriteLine("Uso: DdlMonitor novo <req> [descricao]");
            return 2;
        }
        var path = ScriptFolderInitializer.CreateForReq(options.ScriptsFolder, req, string.Join(' ', args.Skip(2)), DateOnly.FromDateTime(DateTime.Today));
        Console.WriteLine($"Criado: {path}");
        return 0;
    }

    if (cmd is not ("rodar" or "reqs"))
    {
        Console.Error.WriteLine("Uso: DdlMonitor [rodar] [--tudo] | DdlMonitor novo <req> [descricao] | DdlMonitor reqs [AAAA-MM-DD]");
        return 2;
    }

    var errors = options.Validate();
    if (errors.Count > 0) { foreach (var e in errors) Console.Error.WriteLine("Configuracao: " + e); return 2; }
    ScriptFolderInitializer.EnsureFolder(options.ScriptsFolder);

    var folderSource = new FolderDdlSource(options.ScriptsFolder);
    IDdlSource source = options.Diario.Enabled
        ? new CompositeDdlSource(folderSource, new DiarioDdlSource(options.Diario))
        : folderSource;
    var svn = new SvnCliClient(options.Svn, new ProcessRunner());
    var mapper = new VersionDatabaseMapper(options.VersionMap);

    if (cmd == "reqs")
    {
        var since = args.Length > 1 && DateOnly.TryParseExact(args[1], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : options.ResolveStartDate(DateOnly.FromDateTime(DateTime.Today));
        foreach (var w in folderSource.FolderWarnings()) Console.WriteLine("AVISO " + w);
        foreach (var folder in options.Svn.Folders)
        {
            var db = mapper.Resolve(folder)?.Database ?? "(sem banco mapeado)";
            Console.WriteLine($"\n{VersionDatabaseMapper.LastSegment(folder)} -> {db}  (desde {since:yyyy-MM-dd})");
            var commits = await svn.GetCommitsAsync(folder, null, since, CancellationToken.None);
            foreach (var g in commits.Where(c => c.Req is not null).GroupBy(c => c.Req!.Value).OrderBy(g => g.Key))
            {
                var res = await source.GetAsync(g.Key, CancellationToken.None);
                Console.WriteLine($"  Req {g.Key}  r{string.Join(",r", g.Select(c => c.Revision))}  {(res.Script is null ? "SEM SCRIPT" : "script: " + res.Script.Origin)}");
                foreach (var w in res.Warnings) Console.WriteLine("    AVISO " + w);
            }
        }
        return 0;
    }

    // --- rodar ---
    var services = new ServiceCollection();
    services.AddLogging(b =>
    {
        b.SetMinimumLevel(LogLevel.Information);
        b.AddSimpleConsole(o => { o.SingleLine = true; o.TimestampFormat = "HH:mm:ss "; });
        // logs no stderr: o stdout fica so com o relatorio
        b.Services.Configure<Microsoft.Extensions.Logging.Console.ConsoleLoggerOptions>(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
    });
    services.AddSingleton(options);
    services.AddSingleton<ISvnClient>(svn);
    services.AddSingleton(source);
    services.AddSingleton<ISchemaInspector>(new MySqlSchemaInspector(options.Mysql));
    services.AddSingleton(mapper);
    services.AddSingleton<IStateStore>(new JsonStateStore(options.StatePath));
    services.AddSingleton<MonitorRunner>(sp => new MonitorRunner(options, svn, source, sp.GetRequiredService<ISchemaInspector>(), mapper,
        sp.GetRequiredService<IStateStore>(), sp.GetRequiredService<ILogger<MonitorRunner>>()));
    await using var provider = services.BuildServiceProvider();

    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

    var result = await provider.GetRequiredService<MonitorRunner>()
        .RunAsync(args.Contains("--tudo"), folderSource.FolderWarnings(), cts.Token);

    if (!result.HasContent)
    {
        Console.WriteLine("Sem novidades.");
        return 0;
    }

    Console.WriteLine(ReportFormatter.ToText(result));
    var (txt, csv) = ReportWriter.Write(options.ReportsFolder, result);
    Console.WriteLine($"Relatorio: {txt}\nPlanilha:  {csv}");
    if (options.Smtp.Enabled)
    {
        try { await SmtpNotifier.SendAsync(options.Smtp, result, cts.Token); Console.WriteLine("E-mail enviado."); }
        catch (Exception ex) { Console.Error.WriteLine("Nao foi possivel enviar o e-mail: " + ex.Message); }
    }
    return result.ExitCode;
}
catch (OperationCanceledException) { Console.Error.WriteLine("Cancelado."); return 2; }
catch (Exception ex) when (ex is SvnException or StateException or InvalidOperationException or IOException)
{
    Console.Error.WriteLine("Erro: " + ex.Message);
    return 2;
}
catch (Exception ex) { Console.Error.WriteLine("Erro inesperado: " + ex); return 2; }
