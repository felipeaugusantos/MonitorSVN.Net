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

    [Theory]
    [InlineData("587", true)]
    [InlineData("0", false)]
    [InlineData("65536", false)]
    [InlineData("", false)]
    public void Port(string text, bool ok) => Assert.Equal(ok, SettingsValidation.Port(text) is null);

    [Theory]
    [InlineData("", true)]
    [InlineData("a@b.com", true)]
    [InlineData("a@b.com; c@d.org", true)]
    [InlineData("a@b", false)]
    [InlineData("a b@c.com", false)]
    [InlineData("a@b.com; xx", false)]
    public void EmailList(string text, bool ok) => Assert.Equal(ok, SettingsValidation.EmailList(text) is null);

    [Theory]
    [InlineData("", true)]
    [InlineData("https://chat.googleapis.com/v1/spaces/X/messages?key=1", true)]
    [InlineData("http://chat.googleapis.com/x", false)]
    [InlineData("abc", false)]
    public void Webhook(string text, bool ok) => Assert.Equal(ok, SettingsValidation.Webhook(text) is null);
}
