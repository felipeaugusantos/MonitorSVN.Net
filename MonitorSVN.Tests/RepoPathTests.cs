using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class RepoPathTests
{
    [Theory]
    [InlineData("^/Plugin-Reforma\r\n", "/Plugin-Reforma/")]
    [InlineData("^/", "/")]
    [InlineData("^/a/b%20c", "/a/b c/")]
    public void Normaliza_o_caminho_do_svn_info(string raw, string expected) =>
        Assert.Equal(expected, SvnLogParser.NormalizeRepoPath(raw));

    private const string XmlRaizDoRepositorio = """
        <log>
          <logentry revision="10"><author>ana</author><date>2026-12-09T12:00:00.000000Z</date>
            <paths><path kind="file" action="M">/1.2.3/src/a.pas</path></paths></logentry>
        </log>
        """;

    private static readonly DateOnly Day = DateOnly.FromDateTime(DateTime.Parse("2026-12-09T12:00:00Z").ToLocalTime());

    [Fact]
    public void Repositorio_proprio_so_e_lido_com_o_caminho_relativo_a_raiz()
    {
        // a URL termina em /Plugin-Reforma, mas o log vem a partir da raiz do repositorio ("/1.2.3/...")
        Assert.Empty(SvnLogParser.Parse(XmlRaizDoRepositorio, "/Plugin-Reforma/", Day, Day, Array.Empty<string>()));
        var found = SvnLogParser.Parse(XmlRaizDoRepositorio, "/", Day, Day, Array.Empty<string>());
        Assert.Equal("1.2.3", Assert.Single(found).Version);
    }

    [Fact]
    public void Caminhos_ignorados_sao_informados()
    {
        var skipped = new List<string>();
        SvnLogParser.Parse(XmlRaizDoRepositorio, "/Plugin-Reforma/", Day, Day, Array.Empty<string>(), skipped);
        Assert.Contains(skipped, s => s.Contains("/1.2.3/src/a.pas"));
    }
}

public class ProjectDirTests
{
    private static readonly DateOnly Day = DateOnly.FromDateTime(DateTime.Parse("2026-12-09T12:00:00Z").ToLocalTime());

    private static string Xml(params string[] paths) =>
        "<log><logentry revision=\"7\"><author>ana</author><date>2026-12-09T12:00:00.000000Z</date><paths>" +
        string.Concat(paths.Select(p => $"<path kind=\"file\" action=\"M\">{p}</path>")) +
        "</paths></logentry></log>";

    [Fact]
    public void Diretorio_sem_pastas_de_versao_e_a_propria_versao()
    {
        var found = SvnLogParser.Parse(Xml("/Plugin-Reforma/View/a.pas", "/Plugin-Reforma/Calculo/b.pas"),
            "/Plugin-Reforma/", Day, Day, Array.Empty<string>());
        Assert.Equal("Plugin-Reforma", Assert.Single(found).Version);
    }

    [Fact]
    public void Diretorio_com_pastas_de_versao_continua_ignorando_pastas_comuns()
    {
        var skipped = new List<string>();
        var found = SvnLogParser.Parse(Xml("/Base/1.2.3.4/a.pas", "/Base/src/b.pas"),
            "/Base/", Day, Day, Array.Empty<string>(), skipped);
        Assert.Equal("1.2.3.4", Assert.Single(found).Version);
        Assert.Single(skipped);
    }

    [Fact]
    public void Limpeza_preserva_registro_com_erro_do_diretorio_de_projeto()
    {
        var row = new MonitorSVN.Models.LogEntry { Version = "Plugin-Reforma", Status = MonitorSVN.Models.BuildStatus.Error };
        Assert.Empty(HistoryCleanup.DismissInvalidVersions(new[] { row }, new[] { "/Plugin-Reforma/" }));
    }
}
