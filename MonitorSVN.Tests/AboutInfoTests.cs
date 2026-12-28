using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class AboutInfoTests
{
    [Fact]
    public void Hash_is_grouped_in_eights_and_compared_ignoring_format()
    {
        const string h = "F89A59E80880F0D0537460305A73A39FE8019FAEBB7134AB0DDCE7F378F8372D";
        Assert.Equal("F89A59E8 0880F0D0 53746030 5A73A39F E8019FAE BB7134AB 0DDCE7F3 78F8372D", AboutInfo.GroupHash(h));
        Assert.Equal("calculando…", AboutInfo.GroupHash("calculando…"));
        Assert.Equal(HashMatch.Match, AboutInfo.CompareHash(AboutInfo.GroupHash(h).ToLowerInvariant(), h));
        Assert.Equal(HashMatch.Match, AboutInfo.CompareHash("  " + h.Insert(8, "-"), h));
        Assert.Equal(HashMatch.Partial, AboutInfo.CompareHash("f89a59e8", h));
        Assert.Equal(HashMatch.Differs, AboutInfo.CompareHash("f89a59e9", h));
        Assert.Equal(HashMatch.Empty, AboutInfo.CompareHash("  ", h));
        Assert.Equal(HashMatch.Differs, AboutInfo.CompareHash("abc", ""));
    }

    [Fact]
    public void Paths_are_trimmed_in_the_middle()
    {
        const string p = @"C:\Users\Enzo\Downloads\MonitorSVN.Net\publish\MonitorSVN.exe";
        var t = AboutInfo.MiddleTrim(p, 40);
        Assert.Equal(40, t.Length);
        Assert.StartsWith(@"C:\Users", t);
        Assert.EndsWith("MonitorSVN.exe", t);
        Assert.Contains("…", t);
        Assert.Equal("curto", AboutInfo.MiddleTrim("curto", 40));
    }

    [Theory]
    [InlineData(20, "menos de 1 min")]
    [InlineData(12 * 60, "12 min")]
    [InlineData(125 * 60, "2 h 05 min")]
    [InlineData(27 * 3600, "1 d 3 h")]
    public void Uptime_is_short_and_readable(int seconds, string expected) =>
        Assert.Equal(expected, AboutInfo.Uptime(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Shortcuts_are_grouped_by_theme_and_every_group_is_known()
    {
        Assert.Equal("Janelas", AboutInfo.GroupOf("Ctrl+Shift+C"));
        Assert.Equal("Tamanho da interface", AboutInfo.GroupOf("Ctrl++ / Ctrl+- / Ctrl+0"));
        Assert.Equal("Geral", AboutInfo.GroupOf("F1"));
        Assert.Equal("Monitor", AboutInfo.GroupOf("F5"));
        Assert.All(Shortcuts.Help, h => Assert.Contains(AboutInfo.GroupOf(h.Gesture), AboutInfo.GroupOrder));
    }

    [Fact]
    public void Urls_lose_their_credentials()
    {
        Assert.Equal("https://svn.exemplo.com/repo", AboutInfo.Redact("https://ana:segredo@svn.exemplo.com/repo"));
        Assert.Equal("https://svn.exemplo.com/repo", AboutInfo.Redact("https://svn.exemplo.com/repo"));
        Assert.Equal("—", AboutInfo.Redact(" "));
    }

    [Fact]
    public void Folder_summary_describes_missing_empty_and_filled_folders()
    {
        var dir = Path.Combine(Path.GetTempPath(), "about-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Equal("não existe ainda", AboutInfo.FolderSummary(dir));
            Directory.CreateDirectory(dir);
            Assert.Equal("existe · vazia", AboutInfo.FolderSummary(dir));
            File.WriteAllText(Path.Combine(dir, "a.log"), new string('x', 2048));
            var s = AboutInfo.FolderSummary(dir);
            Assert.Contains("1 arquivo", s);
            Assert.Contains("a.log", s);
            Assert.Contains("2 KB", s);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Diagnostic_text_lists_sections_and_ends_with_the_footer()
    {
        var text = AboutInfo.DiagnosticText(new[] { new DiagSection("Ambiente", new[] { (".NET", "10.0"), ("Windows", "10") }) }, "1.0", "PC1", new DateTime(2026, 12, 28, 10, 5, 0));
        Assert.StartsWith("[Ambiente]", text);
        Assert.Contains(".NET: 10.0", text);
        Assert.EndsWith("-- Monitor SVN v1.0 · PC1 · 28/12/2026 10:05", text);
    }
}
