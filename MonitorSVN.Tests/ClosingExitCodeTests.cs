using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class ClosingExitCodeTests
{
    [Fact]
    public void Interrupted_bat_is_explained_next_to_the_code()
    {
        var text = ClosingRunner.DescribeExitCode(-1073741510);
        Assert.StartsWith("codigo_bat=-1073741510 (", text);
        Assert.Contains("interrompido por fora", text);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-1)]
    public void Other_codes_stay_as_they_were(int code) => Assert.Equal($"codigo_bat={code}", ClosingRunner.DescribeExitCode(code));
}
