using MonitorSVN.Models;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class ErrorResolutionTests
{
    private static LogEntry E(string rev, string version, BuildStatus status, int hour, bool dismissed = false) => new()
    {
        Revision = rev, Version = version, Author = "ana", Status = status, Dismissed = dismissed,
        Timestamp = new DateTime(2026, 12, 24, hour, 0, 0)
    };

    [Fact]
    public void Error_is_resolved_by_a_later_generated_revision_of_the_same_version()
    {
        var err = E("100", "379.48.2.30.74.9", BuildStatus.Error, 9);
        var ok = E("105", "379.48.2.30.74.9", BuildStatus.Generated, 11);
        var other = E("110", "379.48.2.30.74.8", BuildStatus.Generated, 12);
        var (open, done) = ErrorResolution.Apply([err, ok, other]);
        Assert.Equal((0, 1), (open, done));
        Assert.Same(ok, err.ResolvedBy);
        Assert.True(err.IsResolvedError);
        Assert.Contains("r105", err.ResolvedRevText);
    }

    [Fact]
    public void Error_without_a_later_success_stays_unresolved()
    {
        var older = E("90", "V1", BuildStatus.Generated, 8);       // sucesso ANTES do erro nao resolve
        var err = E("100", "V1", BuildStatus.Error, 9);
        var otherVersion = E("120", "V2", BuildStatus.Generated, 10);
        var pending = E("130", "V1", BuildStatus.Pending, 11);      // ainda nao gerou
        var dismissed = E("140", "V1", BuildStatus.Generated, 12, dismissed: true);   // excluido: nao conta
        var (open, done) = ErrorResolution.Apply([older, err, otherVersion, pending, dismissed]);
        Assert.Equal((1, 0), (open, done));
        Assert.Null(err.ResolvedBy);
        Assert.Contains("Sem solução", ErrorResolution.Describe(err));
    }

    [Fact]
    public void Resolution_is_recomputed_and_cleared_when_the_success_disappears()
    {
        var err = E("100", "V1", BuildStatus.Error, 9);
        var ok = E("105", "V1", BuildStatus.Generated, 11);
        ErrorResolution.Apply([err, ok]);
        Assert.NotNull(err.ResolvedBy);
        ok.Dismissed = true;
        ErrorResolution.Apply([err, ok]);
        Assert.Null(err.ResolvedBy);
    }

    [Fact]
    public void Describe_shows_the_reason_the_suspect_and_the_resolution()
    {
        var err = E("100", "V1", BuildStatus.Error, 9);
        err.ErrorDetail = "falha ao compilar Unit1.pas";
        err.Suspect = "bia (Rev 98)";
        var ok = E("105", "V1", BuildStatus.Generated, 11);
        ErrorResolution.Apply([err, ok]);
        var text = ErrorResolution.Describe(err);
        Assert.Contains("falha ao compilar Unit1.pas", text);
        Assert.Contains("bia (Rev 98)", text);
        Assert.Contains("Resolvido: a revisão r105", text);
    }
}
