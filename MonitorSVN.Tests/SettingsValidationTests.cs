using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class SettingsValidationTests
{
    [Theory]
    [InlineData("", true)]
    [InlineData("https://svn.exemplo.com/repo", true)]
    [InlineData("svn://servidor/repo", true)]
    [InlineData("servidor/repo", false)]
    [InlineData("ftp://x", false)]
    [InlineData("https://", false)]
    public void Url(string text, bool ok) => Assert.Equal(ok, SettingsValidation.Url(text) is null);

    [Theory]
    [InlineData("5", true)]
    [InlineData("1440", true)]
    [InlineData("4", false)]
    [InlineData("1441", false)]
    [InlineData("", false)]
    [InlineData("abc", false)]
    public void Minutes(string text, bool ok) => Assert.Equal(ok, SettingsValidation.Minutes(text) is null);
}
