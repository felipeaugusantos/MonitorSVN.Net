using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class AboutViewTests
{
    private static AboutFacts Facts(string svn = "1.14.3", string svnUrl = "svn://10.0.0.205", string jenkins = "http://jenkins.local/",
        string update = "", bool? updateExists = null, long logs = 0, string exe = @"C:\Apps\MonitorSVN.exe", bool settings = true) =>
        new(settings, svn, svnUrl, jenkins, update, updateExists, logs, exe);

    [Fact]
    public void Healthy_setup_has_a_single_ok_item()
    {
        var items = AboutView.Problems(Facts());
        Assert.Equal(HealthLevel.Ok, Assert.Single(items).Level);
        Assert.Equal("Tudo certo", AboutView.HealthHeadline(items));
    }

    [Fact]
    public void Missing_svn_is_a_problem_pointing_to_its_section()
    {
        var items = AboutView.Problems(Facts(svn: "não encontrado"));
        var p = Assert.Single(items);
        Assert.Equal(HealthLevel.Problem, p.Level);
        Assert.Equal("Cliente SVN", p.Section);
        Assert.Equal("1 problema", AboutView.HealthHeadline(items));
    }

    [Fact]
    public void Placeholder_urls_unreachable_update_folder_big_logs_and_temp_exe_are_warnings()
    {
        var items = AboutView.Problems(Facts(svnUrl: "svn://servidor.exemplo.com.br", jenkins: "", update: @"\\srv\atualizacao", updateExists: false,
            logs: 300L * 1024 * 1024, exe: Path.Combine(Path.GetTempPath(), "x", "MonitorSVN.exe")));
        Assert.Equal(5, items.Count);
        Assert.All(items, i => Assert.Equal(HealthLevel.Warning, i.Level));
        Assert.Equal("5 avisos", AboutView.HealthHeadline(items));
    }

    [Fact]
    public void Without_settings_only_the_machine_checks_apply()
    {
        var items = AboutView.Problems(Facts(svn: "", jenkins: "", settings: false));
        Assert.Equal(HealthLevel.Ok, Assert.Single(items).Level);
    }

    [Fact]
    public void Update_folder_not_checked_yet_is_not_a_warning() =>
        Assert.Equal(HealthLevel.Ok, Assert.Single(AboutView.Problems(Facts(update: @"\\srv\a", updateExists: null))).Level);

    [Theory]
    [InlineData(0, "agora há pouco")]
    [InlineData(5, "há 5 min")]
    [InlineData(180, "há 3 h")]
    [InlineData(60 * 24, "há 1 dia")]
    [InlineData(60 * 24 * 3, "há 3 dias")]
    [InlineData(60 * 24 * 90, "há 3 meses")]
    public void Age_reads_naturally(int minutes, string expected)
    {
        var now = new DateTime(2026, 12, 29, 12, 0, 0);
        Assert.Equal(expected, AboutView.Age(now.AddMinutes(-minutes), now));
    }

    [Fact]
    public void Diag_file_name_has_version_and_time_and_no_odd_characters() =>
        Assert.Equal("diagnostico-monitorsvn-1.0.20261229.0841-20261229-0905.txt",
            AboutView.DiagFileName("1.0.20261229.0841", new DateTime(2026, 12, 29, 9, 5, 0)));

    [Fact]
    public void Tail_returns_the_last_lines_even_when_the_file_is_being_written()
    {
        var dir = Path.Combine(Path.GetTempPath(), "about-tail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllLines(Path.Combine(dir, "monitorsvn-20261228.log"), new[] { "velho" });
            var newest = Path.Combine(dir, "monitorsvn-20261229.log");
            File.WriteAllLines(newest, Enumerable.Range(1, 10).Select(i => "linha " + i));
            using var writer = new FileStream(newest, FileMode.Append, FileAccess.Write, FileShare.Read);   // o app ainda grava

            Assert.Equal(newest, AboutView.LatestLog(dir));
            Assert.Equal(new[] { "linha 8", "linha 9", "linha 10" }, AboutView.TailLines(newest, 3));
            Assert.Empty(AboutView.TailLines(Path.Combine(dir, "nao-existe.log"), 3));
            Assert.Null(AboutView.LatestLog(Path.Combine(dir, "nada")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Update_file_info_reads_size_and_date_and_tolerates_a_missing_file()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, new byte[2048]);
            var info = AboutView.ReadUpdateFile(path);
            Assert.NotNull(info);
            Assert.Equal(2048, info!.Size);
            Assert.Contains("2 KB", AboutView.UpdateFileText(info));
        }
        finally { File.Delete(path); }
        Assert.Null(AboutView.ReadUpdateFile(path));
        Assert.Null(AboutView.ReadUpdateFile(null));
    }

    [Fact]
    public void Connection_line_shows_the_result_and_the_time()
    {
        var ok = AboutView.ConnectionLine("Jenkins", true, "Jenkins respondeu. ", TimeSpan.FromMilliseconds(1230));
        Assert.StartsWith("✓ Jenkins · Jenkins respondeu.", ok);
        Assert.EndsWith("(1,2 s)", ok);
        Assert.StartsWith("✗", AboutView.ConnectionLine("SVN", false, "sem resposta", TimeSpan.FromMilliseconds(20)));
    }

    [Fact]
    public void Release_notes_are_newest_first_and_the_running_version_is_marked()
    {
        var dates = AboutView.Notes.Select(n => n.Date).ToList();
        Assert.Equal(dates.OrderByDescending(d => d).ToList(), dates);
        Assert.All(AboutView.Notes, n => Assert.NotEmpty(n.Items));
        Assert.Equal(20261228, AboutView.ReleaseDate("1.0.20261228.1533"));
        Assert.Equal(0, AboutView.ReleaseDate("abc"));
        Assert.Single(AboutView.Notes, n => AboutView.IsThisRelease(n, "1.0.20261228.1533"));
        Assert.Equal("29/12/2026", AboutView.DateText(AboutView.Notes[0]));
    }

    [Fact]
    public void Shortcuts_filter_by_group_and_text_together()
    {
        var all = new[] { ("Monitor", "F5", "Atualiza"), ("Resumo", "F5", "Atualiza o resumo"), ("Resumo", "Ctrl+E", "Exporta CSV") };
        Assert.Equal(new[] { "Monitor", "Resumo" }, AboutView.Groups(all));
        Assert.Equal(2, all.Count(a => AboutView.ShortcutMatches(a, null, "f5")));
        Assert.Single(all, a => AboutView.ShortcutMatches(a, "Resumo", "f5"));
        Assert.Equal(2, all.Count(a => AboutView.ShortcutMatches(a, "Resumo", "")));
    }
}
