using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class CopyIgnoreTests
{
    [Fact]
    public void Parse_reads_pattern_and_label()
    {
        Assert.Equal(new CopyIgnore.Rule("74.150.100", "Mazza"), CopyIgnore.Parse("74.150.100 = Mazza"));
        Assert.Equal(new CopyIgnore.Rule("40.05", ""), CopyIgnore.Parse("40.05"));
        Assert.Null(CopyIgnore.Parse("mazza"));
        Assert.Null(CopyIgnore.Parse(""));
        Assert.Null(CopyIgnore.Parse("74..150"));
    }

    [Fact]
    public void Client_pattern_matches_whole_parts_inside_the_name()
    {
        var rules = new[] { "74.150.100 = Mazza" };
        Assert.Equal("Mazza", CopyIgnore.Match("379.48.2.30.74.150.100.21", rules)?.Label);
        Assert.Equal("Mazza", CopyIgnore.Match("379.48.2.30.74.150.100.21_CLOUD", rules)?.Label);
        Assert.Null(CopyIgnore.Match("379.48.2.30.74.150.101.21", rules));
        Assert.Null(CopyIgnore.Match("379.48.2.30.174.150.100.21", rules));   // 174 nao e 74
    }

    [Fact]
    public void Leading_zeros_do_not_matter()
    {
        var rules = new[] { "40.05 = Específica" };
        Assert.NotNull(CopyIgnore.Match("379.48.2.40.5", rules));
        Assert.Null(CopyIgnore.Match("379.48.2.40.6", rules));
    }
}
