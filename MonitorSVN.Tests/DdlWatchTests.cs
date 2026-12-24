using DdlCore = global::DdlMonitor;
using MonitorSVN.Models;
using MonitorSVN.Services;

namespace MonitorSVN.Tests;

public class DdlWatchTests
{
    private static AppSettings Settings() => new()
    {
        SvnUrl = "svn://10.0.0.205/",
        SvnExecutable = @"C:\svn\svn.exe",
        Directories = ["/Padrao/027.18/379.48.02.30.FECHADAS/", "svn://10.0.0.205/Padrao/Outra/379.48.2.30.72.461", "/Padrao/027.18/379.48.02.30.FECHADAS"],
        MySqlHost = "10.0.0.35", MySqlPort = 43309, MySqlUser = "felipe", MySqlPassword = "segredo-mysql",
        DiarioHost = "10.0.0.205", DiarioPort = 48658, DiarioDatabase = "diariomsql", DiarioUser = "felipe.santos", DiarioPassword = "segredo-diario",
    };

    [Fact]
    public void Folder_urls_join_svn_url_and_directory_without_duplicates_or_trailing_slash()
    {
        Assert.Equal(
            ["svn://10.0.0.205/Padrao/027.18/379.48.02.30.FECHADAS", "svn://10.0.0.205/Padrao/Outra/379.48.2.30.72.461"],
            DdlWatch.FolderUrls(Settings()));
    }

    [Fact]
    public void Options_come_from_the_monitor_settings_and_work_inside_its_data_folder()
    {
        var o = DdlWatch.BuildOptions(Settings(), @"C:\dados\MonitorSVN");
        Assert.Equal(@"C:\svn\svn.exe", o.Svn.Executable);
        Assert.Equal(("10.0.0.35", 43309, "felipe", "segredo-mysql"), (o.Mysql.Host, o.Mysql.Port, o.Mysql.User, o.Mysql.Password));
        Assert.True(o.Diario.Enabled);
        Assert.Equal(("10.0.0.205", 48658, "diariomsql", "felipe.santos", "segredo-diario"), (o.Diario.Host, o.Diario.Port, o.Diario.Database, o.Diario.User, o.Diario.Password));
        Assert.Equal(@"C:\dados\MonitorSVN\DdlMonitor\scripts", o.ScriptsFolder);
        Assert.Equal(@"C:\dados\MonitorSVN\DdlMonitor\reports", o.ReportsFolder);
        Assert.Equal(@"C:\dados\MonitorSVN\DdlMonitor\state.json", o.StatePath);
        Assert.Equal(MonitorService.CatchUpDays, o.DefaultLookbackDays);
        Assert.Empty(o.Validate());
    }

    [Fact]
    public void Diario_is_off_without_a_diario_user()
    {
        var s = Settings();
        s.DiarioUser = "";
        Assert.False(DdlWatch.BuildOptions(s, @"C:\d").Diario.Enabled);
    }

    [Fact]
    public void Ready_needs_switch_directories_mysql_and_svn_url()
    {
        Assert.True(DdlWatch.IsReady(Settings()));
        var s = Settings(); s.DdlWatchEnabled = false; Assert.False(DdlWatch.IsReady(s));
        s = Settings(); s.Directories = []; Assert.False(DdlWatch.IsReady(s));
        s = Settings(); s.MySqlUser = " "; Assert.False(DdlWatch.IsReady(s));
        s = Settings(); s.MySqlHost = ""; Assert.False(DdlWatch.IsReady(s));
    }

    [Fact]
    public void Enabled_by_default() => Assert.True(new AppSettings().DdlWatchEnabled);

    [Fact]
    public void Summary_has_subject_notices_missing_scripts_and_report_path()
    {
        var r = new DdlCore.Analysis.RunResult { At = DateTimeOffset.Now };
        var obj = DdlCore.Parsing.DdlParser.Parse("CREATE TABLE TCOCMD (A int);")[0];
        r.Rows.Add(new DdlCore.Analysis.ReportRow(474378, "379.48.2.30.72.461", "BANCO_X",
            new DdlCore.Analysis.ObjectResult(obj, DdlCore.Analysis.ObjectStatus.Pending, "tabela nao existe"), 10, "ana", DateTimeOffset.Now));
        r.NoScript.Add(new DdlCore.Analysis.NoScriptReq(555, ["379.48.2.30.72.461"], 11, "bia"));

        var (subject, text) = DdlWatch.Summarize(r, @"C:\r\x.txt", @"C:\s");
        Assert.Equal("1 req(s) com script DDL a aplicar; 1 req(s) sem script cadastrado", subject);
        Assert.Contains("REQ 474378 saiu na versao 379.48.2.30.72.461. Aplicar em: BANCO_X (faltam: TCOCMD).", text);
        Assert.Contains("555", text);
        Assert.Contains(@"C:\r\x.txt", text);
    }

    [Fact]
    public void Nothing_to_say_has_no_subject()
    {
        var (subject, _) = DdlWatch.Summarize(new DdlCore.Analysis.RunResult { At = DateTimeOffset.Now }, "x", "y");
        Assert.Null(subject);
    }
}

public class DdlWatchWarningsTests
{
    [Fact]
    public void Notification_text_carries_the_first_warnings_with_their_reason()
    {
        var r = new DdlCore.Analysis.RunResult { At = DateTimeOffset.Now };
        r.NoScript.Add(new DdlCore.Analysis.NoScriptReq(555, ["379.48.2.30.72.461"], 11, "bia"));
        for (var i = 1; i <= 7; i++) r.Warnings.Add($"Req {i}: aviso {i}");
        var (_, text) = DdlWatch.Summarize(r, @"C:\r.txt", @"C:\s");
        Assert.Contains("Avisos:", text);
        Assert.Contains("- Req 1: aviso 1", text);
        Assert.Contains("- Req 5: aviso 5", text);
        Assert.DoesNotContain("aviso 6", text);
        Assert.Contains("e mais 2", text);
    }
}
