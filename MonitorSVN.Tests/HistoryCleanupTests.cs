using MonitorSVN.Models;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class HistoryCleanupTests
{
    private static LogEntry Row(string version, BuildStatus status, bool dismissed = false) =>
        new() { Version = version, Revision = "1", Author = "ana", Status = status, Dismissed = dismissed };

    [Theory]
    [InlineData("src")]
    [InlineData("padra_atualizado")]
    [InlineData("")]
    public void Erro_com_versao_invalida_e_descartado(string version)
    {
        var row = Row(version, BuildStatus.Error);
        var result = HistoryCleanup.DismissInvalidVersions(new[] { row });
        Assert.Single(result);
        Assert.True(row.Dismissed);
    }

    [Fact]
    public void Erro_com_versao_valida_permanece()
    {
        var row = Row("379.48.2.30.74.111", BuildStatus.Error);
        Assert.Empty(HistoryCleanup.DismissInvalidVersions(new[] { row }));
        Assert.False(row.Dismissed);
    }

    [Fact]
    public void Registro_que_nao_e_erro_nunca_e_escondido()
    {
        var rows = Enum.GetValues<BuildStatus>().Where(s => s != BuildStatus.Error).Select(s => Row("src", s)).ToList();
        Assert.Empty(HistoryCleanup.DismissInvalidVersions(rows));
        Assert.All(rows, r => Assert.False(r.Dismissed));
    }

    [Fact]
    public void Registro_ja_excluido_nao_e_contado_de_novo()
    {
        var row = Row("src", BuildStatus.Error, dismissed: true);
        Assert.Empty(HistoryCleanup.DismissInvalidVersions(new[] { row }));
    }
}
