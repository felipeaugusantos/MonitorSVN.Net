using MonitorSVN.Models;
using MonitorSVN.Services;

namespace MonitorSVN.Tests;

public class SettingsAuditTests
{
    private static List<string> Diff(AppSettings before, Action<AppSettings> change)
    {
        var a = SettingsAudit.Snapshot(before);
        change(before);
        return SettingsAudit.Changes(a, SettingsAudit.Snapshot(before));
    }

    [Fact]
    public void Nothing_changed_means_no_lines() => Assert.Empty(Diff(new AppSettings(), _ => { }));

    [Fact]
    public void Scalar_change_shows_old_and_new_value()
    {
        var lines = Diff(new AppSettings(), s => { s.SlowAfterMinutes = 90; s.AutoClose = true; });
        Assert.Contains("Aviso de build demorando (min): '60' -> '90'", lines);
        Assert.Contains("Fechar automaticamente: 'nao' -> 'sim'", lines);
        Assert.Equal(2, lines.Count);
    }

    [Fact]
    public void Secrets_are_never_written_to_the_log()
    {
        var lines = Diff(new AppSettings(), s =>
        {
            s.Password = "senha-do-jenkins";
            s.SmtpPassword = "senha-smtp";
            s.ChatWebhook = "https://chat.googleapis.com/v1/spaces/X/messages?key=K&token=T";
        });
        var all = string.Join("\n", lines);
        Assert.DoesNotContain("senha-do-jenkins", all);
        Assert.DoesNotContain("senha-smtp", all);
        Assert.DoesNotContain("googleapis", all);
        Assert.DoesNotContain("token=T", all);
        Assert.Contains("Senha do Jenkins: alterada", lines);
        Assert.Contains("Senha SMTP: alterada", lines);
        Assert.Contains("Webhook do Google Chat: alterada", lines);
    }

    [Fact]
    public void Clearing_a_secret_is_reported_as_removed()
    {
        var s = new AppSettings { ChatWebhook = "https://chat.googleapis.com/x" };
        Assert.Contains("Webhook do Google Chat: removida", Diff(s, x => x.ChatWebhook = ""));
    }

    [Fact]
    public void List_changes_list_each_added_and_removed_item()
    {
        var s = new AppSettings { Directories = new() { "/a", "/b" }, IgnoredUsers = new() { "ana" } };
        var lines = Diff(s, x => { x.Directories = new() { "/b", "/c" }; x.IgnoredUsers.Add("bia"); });
        Assert.Contains("Diretorios monitorados: incluido '/c'", lines);
        Assert.Contains("Diretorios monitorados: removido '/a'", lines);
        Assert.Contains("Usuarios ignorados: incluido 'bia'", lines);
        Assert.Equal(3, lines.Count);
    }

    [Fact]
    public void Credentials_inside_urls_are_masked()
    {
        var lines = Diff(new AppSettings(), s =>
        {
            s.SvnUrl = "svn://usuario:segredo@srv.exemplo.com";
            s.BuildUrlTemplate = "http://j/job/x/build?token=abc123&cause=teste";
        });
        var all = string.Join("\n", lines);
        Assert.DoesNotContain("segredo", all);
        Assert.DoesNotContain("abc123", all);
        Assert.Contains("svn://***@srv.exemplo.com", all);
        Assert.Contains("cause=teste", all);
    }

    [Fact]
    public void Long_templates_are_cut_to_one_line()
    {
        var lines = Diff(new AppSettings(), s => s.ChatLineTemplate = new string('x', 300) + "\nsegunda linha");
        var line = Assert.Single(lines);
        Assert.DoesNotContain('\n', line);
        Assert.True(line.Length < 200);
        Assert.Contains("…", line);
    }

    [Fact]
    public void Summary_has_no_secrets_and_shows_the_jenkins_host_only()
    {
        var s = new AppSettings
        {
            JenkinsUrl = "http://admin:pw123@jenkins.local:8080/job/x?token=zzz",
            Password = "pw-jenkins", SmtpPassword = "pw-smtp", ChatWebhook = "https://chat.googleapis.com/k",
            Directories = new() { "/a", "/b" }, ChatEnabled = true
        };
        var text = SettingsAudit.Summary(s);
        Assert.Contains("2 diretorio(s)", text);
        Assert.Contains("aviso Chat=sim", text);
        Assert.Contains("Jenkins=jenkins.local:8080", text);
        foreach (var secret in new[] { "pw123", "pw-jenkins", "pw-smtp", "googleapis", "zzz" })
            Assert.DoesNotContain(secret, text);
    }
}
