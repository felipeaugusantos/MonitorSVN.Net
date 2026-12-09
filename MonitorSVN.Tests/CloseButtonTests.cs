using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class CloseButtonTests
{
    [Fact]
    public void Habilita_so_quando_gerado_com_arquivos_e_sem_fechamento_rodando() =>
        Assert.True(VersionFolders.CanClose(generated: true, FolderState.Open, closingActive: false));

    [Theory]
    [InlineData(FolderState.Missing)]
    [InlineData(FolderState.Empty)]
    [InlineData(FolderState.Closed)]
    public void Desabilita_quando_nao_ha_arquivos_para_fechar(FolderState state) =>
        Assert.False(VersionFolders.CanClose(generated: true, state, closingActive: false));

    [Fact]
    public void Desabilita_enquanto_a_versao_nao_foi_gerada() =>
        Assert.False(VersionFolders.CanClose(generated: false, FolderState.Open, closingActive: false));

    [Fact]
    public void Desabilita_na_instancia_somente_leitura() =>
        Assert.False(VersionFolders.CanClose(generated: true, FolderState.Open, closingActive: false, isMonitor: false));

    [Fact]
    public void Desabilita_com_fechamento_na_fila_ou_rodando() =>
        Assert.False(VersionFolders.CanClose(generated: true, FolderState.Open, closingActive: true));
}
