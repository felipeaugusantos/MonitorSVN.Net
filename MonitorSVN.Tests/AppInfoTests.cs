using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class AppInfoTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "msvn-upd-" + Guid.NewGuid().ToString("N"));

    public AppInfoTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData("1.0.20261224.1108", "1.0.20261224.1108")]
    [InlineData("1.0.20261224.1108+abc123", "1.0.20261224.1108")]
    [InlineData(" 2.1.0.5 ", "2.1.0.5")]
    public void ParseVersion_accepts_the_app_format(string text, string expected) =>
        Assert.Equal(System.Version.Parse(expected), AppInfo.ParseVersion(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    public void ParseVersion_rejects_garbage(string? text) => Assert.Null(AppInfo.ParseVersion(text));

    [Fact]
    public void Version_of_the_running_app_is_parseable() => Assert.NotNull(AppInfo.ParseVersion(AppInfo.Version));

    [Fact]
    public async Task FindNewer_reports_a_newer_exe_and_ignores_same_or_older()
    {
        // qualquer binario .NET com recurso de versao serve de "MonitorSVN.exe" para o teste
        File.Copy(typeof(AppInfo).Assembly.Location, Path.Combine(_dir, AppInfo.ExeName));
        var published = AppInfo.ParseVersion(AppInfo.Version)!;

        var older = await AppInfo.FindNewerAsync(_dir, "0.0.0.1", TimeSpan.FromSeconds(5), default);
        Assert.NotNull(older);
        Assert.Equal(published, older!.Value.Latest);
        Assert.EndsWith(AppInfo.ExeName, older.Value.Path);

        Assert.Null(await AppInfo.FindNewerAsync(_dir, AppInfo.Version, TimeSpan.FromSeconds(5), default));   // igual
        Assert.Null(await AppInfo.FindNewerAsync(_dir, "99.0.0.0", TimeSpan.FromSeconds(5), default));        // exe e mais velho
    }

    [Fact]
    public async Task FindNewer_is_quiet_without_folder_exe_or_valid_current_version()
    {
        Assert.Null(await AppInfo.FindNewerAsync("", "1.0.0.0", TimeSpan.FromSeconds(1), default));
        Assert.Null(await AppInfo.FindNewerAsync(_dir, "1.0.0.0", TimeSpan.FromSeconds(1), default));   // sem o exe na pasta
        Assert.Null(await AppInfo.FindNewerAsync(Path.Combine(_dir, "nao-existe"), "1.0.0.0", TimeSpan.FromSeconds(1), default));
        Assert.Null(await AppInfo.FindNewerAsync(_dir, "versao-invalida", TimeSpan.FromSeconds(1), default));
    }

    [Fact]
    public async Task Sha256_matches_the_known_hash_of_a_file()
    {
        var f = Path.Combine(_dir, "a.txt");
        await File.WriteAllTextAsync(f, "abc");
        Assert.Equal("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", await AppInfo.Sha256Async(f, default));
    }
}
