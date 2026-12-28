using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class SettingsViewTests
{
    private static SettingsForm Form(string scan = "60", string pwd = "x", string[]? dirs = null) => new(
        "http://svn/x", dirs ?? ["a"], [], "u", pwd, true, "http://b", "http://j", "C:\\r", "", "", scan, "30", false, [], [], true);

    [Fact]
    public void Only_the_changed_section_is_reported()
    {
        var changed = SettingsView.ChangedSections(Form(), Form(scan: "15"));
        Assert.Equal([SettingsSection.Tempos], changed);
        Assert.Empty(SettingsView.ChangedSections(Form(), Form()));
        Assert.Equal([SettingsSection.Jenkins], SettingsView.ChangedSections(Form(), Form(pwd: "y")));
        Assert.Equal([SettingsSection.Svn], SettingsView.ChangedSections(Form(), Form(dirs: ["a", "b"])));
    }

    [Fact]
    public void State_text_covers_saved_changed_and_invalid()
    {
        Assert.Equal("Tudo salvo", SettingsView.StateText(0, 0));
        Assert.Contains("1 seção", SettingsView.StateText(1, 0));
        Assert.Contains("3 seções", SettingsView.StateText(3, 0));
        Assert.Contains("2 campos precisam", SettingsView.StateText(1, 2));
        Assert.Contains("1 campo precisa", SettingsView.StateText(0, 1));
    }

    [Theory]
    [InlineData("senha", SettingsSection.Jenkins, true)]
    [InlineData("SENHA token", SettingsSection.Jenkins, true)]
    [InlineData("minutos", SettingsSection.Tempos, true)]
    [InlineData("copia", SettingsSection.Copia, true)]
    [InlineData("varredura", SettingsSection.Svn, false)]
    [InlineData("", SettingsSection.Svn, true)]
    public void Search_ignores_case_and_accents(string q, SettingsSection s, bool expected) =>
        Assert.Equal(expected, SettingsView.SectionMatches(s, q));

    [Fact]
    public void Health_summary_names_the_failures()
    {
        var r = new List<SettingsView.TestOutcome>
        {
            new("SVN", SettingsSection.Svn, true), new("Jenkins", SettingsSection.Jenkins, false),
            new("Pastas", SettingsSection.Pastas, true), new("MySQL", SettingsSection.Ddl, true), new("Diário", SettingsSection.Ddl, true),
        };
        Assert.Equal("4 de 5 OK; Jenkins falhou.", SettingsView.HealthSummary(r));
        Assert.Equal(SettingsSection.Jenkins, SettingsView.FirstFailed(r));
        r[2] = r[2] with { Ok = false };
        Assert.Equal("3 de 5 OK; Jenkins e Pastas falharam.", SettingsView.HealthSummary(r));
        Assert.Equal("Nenhum teste feito ainda.", SettingsView.HealthSummary([new("SVN", SettingsSection.Svn, null)]));
        Assert.Equal("1 de 1 OK.", SettingsView.HealthSummary([new("SVN", SettingsSection.Svn, true)]));
    }

    [Fact]
    public void Badge_text_has_time_and_elapsed()
    {
        var t = new DateTime(2026, 1, 1, 14, 32, 0);
        Assert.Equal("✓ Conectado · 14:32 · 230 ms", SettingsView.BadgeText("✓ Conectado", t, TimeSpan.FromMilliseconds(230)));
        Assert.Equal("✓ ok · 14:32 · 2,5 s".Replace(',', System.Globalization.CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator[0]),
            SettingsView.BadgeText("✓ ok", t, TimeSpan.FromMilliseconds(2500)));
    }

    [Fact]
    public void List_helpers()
    {
        Assert.Equal("nenhum diretório", SettingsView.CountText(0, "diretório", "diretórios"));
        Assert.Equal("1 diretório", SettingsView.CountText(1, "diretório", "diretórios"));
        Assert.Equal("12 diretórios", SettingsView.CountText(12, "diretório", "diretórios"));
        Assert.Equal(["a", "b", "c"], SettingsView.SplitItems("a\r\nb; c\n\n"));
        Assert.Empty(SettingsView.SplitItems(null));
        Assert.True(SettingsView.IsDuplicate(["Ana"], " ana "));
        Assert.False(SettingsView.IsDuplicate(["Ana"], "bia"));
        Assert.Equal("", SettingsView.ReachText(0, 0, []));
        Assert.StartsWith("✓", SettingsView.ReachText(2, 2, []));
        Assert.Contains("1 de 2 acessíveis", SettingsView.ReachText(1, 2, ["\\\\x"]));
    }

    [Fact]
    public void Next_scans_follow_the_clock_and_reject_invalid()
    {
        var now = new DateTime(2026, 1, 5, 13, 20, 0);
        Assert.Equal("Próximas verificações: 14:00, 15:00, 16:00", SettingsView.NextScans("60", now));
        Assert.Equal("Próximas verificações: 13:30, 13:45, 14:00", SettingsView.NextScans("15", now));
        Assert.Equal("", SettingsView.NextScans("2", now));
        Assert.Equal("", SettingsView.NextScans("abc", now));
    }

    [Fact]
    public void Ddl_summary_never_has_a_password_and_flags_missing()
    {
        var s = SettingsView.DdlSummary("", 3306, "", "10.0.0.205", 48658, "diariomsql", "5.1");
        Assert.Contains("MySQL: não configurado", s);
        Assert.Contains("10.0.0.205:48658 / diariomsql (versão 5.1)", s);
    }
}
