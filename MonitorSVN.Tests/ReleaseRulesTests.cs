using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class ReleaseRulesTests
{
    private static readonly string[] Jobs =
    {
        "379.48.2.30.74.150.100.19", "379.48.2.30.74.150.100.21", "379.48.2.30.74.150.100.20",
        "379.48.2.30.74.150.101.5", "379.48.2.40.5"
    };

    [Fact]
    public void Parse_splits_version_and_build_and_ignores_suffixes()
    {
        Assert.Equal(("379.48.2.30.74.150.100", 21), ReleaseRules.Parse("379.48.2.30.74.150.100.21"));
        Assert.Equal(("379.48.2.30.74.150.100", 21), ReleaseRules.Parse("379.48.2.30.74.150.100.21_CLOUD"));
        Assert.Equal(("379.48.2.30.74.150.100", 21), ReleaseRules.Parse("379.48.2.30.74.150.100.21_LOCAL"));
    }

    [Theory]
    [InlineData("379.48.2.40.5")]
    [InlineData("379.48.2.30.74.150")]
    [InlineData("abc")]
    [InlineData("379.48.2.30.74.150.100.x")]
    public void Parse_rejects_names_without_a_build(string name) => Assert.Null(ReleaseRules.Parse(name));

    [Fact]
    public void Highest_build_of_the_same_version_is_the_latest()
    {
        Assert.Equal((ReleaseVerdict.Latest, "379.48.2.30.74.150.100.21"), ReleaseRules.Evaluate("379.48.2.30.74.150.100.21_CLOUD", Jobs));
    }

    [Fact]
    public void Older_build_is_not_latest_and_names_the_latest()
    {
        Assert.Equal((ReleaseVerdict.NotLatest, "379.48.2.30.74.150.100.21"), ReleaseRules.Evaluate("379.48.2.30.74.150.100.19", Jobs));
    }

    [Fact]
    public void Other_versions_do_not_interfere()
    {
        Assert.Equal(ReleaseVerdict.Latest, ReleaseRules.Evaluate("379.48.2.30.74.150.101.5", Jobs).Verdict);
    }

    [Fact]
    public void Unknown_when_the_name_has_no_build_and_latest_when_jenkins_lacks_it()
    {
        Assert.Equal(ReleaseVerdict.Unknown, ReleaseRules.Evaluate("379.48.2.40.5", Jobs).Verdict);
        Assert.Equal(ReleaseVerdict.Latest, ReleaseRules.Evaluate("379.48.2.30.74.150.100.22", Jobs).Verdict);
    }

    [Fact]
    public void Releases_are_listed_newest_first()
    {
        Assert.Equal(new[] { "379.48.2.30.74.150.100.21", "379.48.2.30.74.150.100.20", "379.48.2.30.74.150.100.19" },
            ReleaseRules.Releases("379.48.2.30.74.150.100.19", Jobs));
    }
}
