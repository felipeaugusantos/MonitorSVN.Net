using MonitorSVN.Models;
using MonitorSVN.Services;

namespace MonitorSVN.Tests;

public class ParserTests
{
    private const string Dir = "/Padrao/027.18/27.18.379/379.48.02.REV.FECHADAs/379.48.02.30.FECHADAS/";

    // datas em UTC; o parser converte para o horario local
    private static string Xml(string utcDate) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <log>
          <logentry revision="48231">
            <author>ana.souza</author>
            <date>{utcDate}</date>
            <paths>
              <path action="M" kind="file">{Dir}379.48.2.30.74.150/src/untMain.pas</path>
              <path action="M" kind="file">{Dir}379.48.2.30.74.150/src/untFuncoes.pas</path>
              <path action="A" kind="dir">{Dir}379.48.2.30.74.152</path>
            </paths>
          </logentry>
          <logentry revision="48230">
            <author>carla.dias</author>
            <date>{utcDate}</date>
            <paths>
              <path action="A" kind="dir" copyfrom-path="/outro/caminho" copyfrom-rev="1">{Dir}379.48.2.30.72.88</path>
              <path action="M" kind="file">/Outro/Lugar/arquivo.pas</path>
            </paths>
          </logentry>
        </log>
        """;

    private static (string Utc, DateOnly Day) Now()
    {
        var local = DateTime.Now;
        return (local.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.000000Z"), DateOnly.FromDateTime(local));
    }

    private static string XmlWith(string utcDate, params string[] paths) =>
        "<log><logentry revision=\"510734\"><author>matheus</author><date>" + utcDate + "</date><paths>" +
        string.Concat(paths.Select(p => $"<path action=\"M\" kind=\"file\">{p}</path>")) + "</paths></logentry></log>";

    [Theory]
    [InlineData("379.48.2.30.74.150", true)]
    [InlineData("379.48.2.30.74.111_VALPEMEC", true)]
    [InlineData("379.48.2.30.74.111-VALPEMEC", true)]
    [InlineData("379.48.02.30", true)]
    [InlineData("src", false)]
    [InlineData("padra_atualizado", false)]
    [InlineData("trunk", false)]
    [InlineData("379.48.02.REV.FECHADAs", false)]
    [InlineData("379.48.2.30.74.150.100.C", true)]
    [InlineData("379.48.2.30.74.150.45.C", true)]
    [InlineData("379.48.02.30.FECHADAS", false)]
    [InlineData("379", false)]
    [InlineData("", false)]
    public void Version_names_are_numbers_with_dots_and_an_optional_suffix(string name, bool expected) =>
        Assert.Equal(expected, SvnLogParser.IsVersionName(name));

    [Theory]
    [InlineData("379.48.2.30.74.111_VALPEMEC", true)]
    [InlineData("379.48.2.30.74.150", true)]
    [InlineData("27.18.379", false)]       // pasta de nivel acima, nao uma versao
    [InlineData("379.48.02.REV.FECHADAs", false)]
    [InlineData("versoes", false)]
    public void Only_long_version_names_make_the_monitored_dir_a_version(string name, bool expected) =>
        Assert.Equal(expected, SvnLogParser.IsVersionDirName(name));

    [Fact]
    public void Folders_that_are_not_versions_never_become_versions()
    {
        var (utc, day) = Now();
        var xml = XmlWith(utc, Dir + "src/untMain.pas", Dir + "padra_atualizado/x.pas", Dir + "trunk", Dir + "379.48.2.30.74.150/src/a.pas");

        var changes = SvnLogParser.Parse(xml, Dir, day, Array.Empty<string>());

        Assert.Equal("379.48.2.30.74.150", Assert.Single(changes).Version);
    }

    [Fact]
    public void A_monitored_dir_that_is_itself_a_version_uses_its_own_name()
    {
        var (utc, day) = Now();
        const string versionDir = "/Padrao/027.18/27.18.379/379.48.2.30.74.111_VALPEMEC/";
        var xml = XmlWith(utc, versionDir + "src/untMain.pas", versionDir + "padra_atualizado/x.pas", versionDir + "leiame.txt");

        var changes = SvnLogParser.Parse(xml, versionDir, day, Array.Empty<string>());

        var change = Assert.Single(changes);   // varios arquivos do mesmo commit = uma versao so
        Assert.Equal("379.48.2.30.74.111_VALPEMEC", change.Version);
        Assert.Equal("510734", change.Revision);
    }

    [Fact]
    public void Copies_with_a_letter_suffix_are_separate_versions_inside_the_closed_folder()
    {
        var (utc, day) = Now();
        const string dir = "/Padrao/027.18/27.18.379/379.48.02.REV.FECHADAs/379.48.02.30.FECHADAS/";
        var xml = XmlWith(utc, dir + "379.48.2.30.74.150.45.C/a.dpk", dir + "379.48.2.30.74.150.100.C/b.dpk");

        var versions = SvnLogParser.Parse(xml, dir, day, Array.Empty<string>()).Select(c => c.Version).ToList();

        Assert.Equal(new[] { "379.48.2.30.74.150.100.C", "379.48.2.30.74.150.45.C" }, versions);
    }

    [Fact]
    public void A_version_named_dir_that_holds_version_subfolders_still_lists_them()
    {
        var (utc, day) = Now();
        const string parent = "/Padrao/379.48.2.30.74/";
        var xml = XmlWith(utc, parent + "379.48.2.30.74.150/src/a.pas");

        Assert.Equal("379.48.2.30.74.150", Assert.Single(SvnLogParser.Parse(xml, parent, day, Array.Empty<string>())).Version);
    }

    [Fact]
    public void Parse_returns_one_change_per_version_and_skips_copies_and_other_paths()
    {
        var (utc, day) = Now();
        var changes = SvnLogParser.Parse(Xml(utc), Dir, day, Array.Empty<string>());

        Assert.Equal(2, changes.Count);
        Assert.Contains(changes, c => c.Revision == "48231" && c.Version == "379.48.2.30.74.150" && c.Author == "ana.souza");
        Assert.Contains(changes, c => c.Revision == "48231" && c.Version == "379.48.2.30.74.152");
        Assert.DoesNotContain(changes, c => c.Version == "379.48.2.30.72.88"); // copia (copyfrom)
    }

    [Fact]
    public void Parse_ignores_configured_users_case_insensitively()
    {
        var (utc, day) = Now();
        var changes = SvnLogParser.Parse(Xml(utc), Dir, day, new[] { "ANA.SOUZA" });
        Assert.Empty(changes);
    }

    [Fact]
    public void Parse_skips_commits_from_other_days()
    {
        var (utc, day) = Now();
        var changes = SvnLogParser.Parse(Xml(utc), Dir, day.AddDays(-1), Array.Empty<string>());
        Assert.Empty(changes);
    }

    [Fact]
    public void Parse_handles_empty_output()
    {
        Assert.Empty(SvnLogParser.Parse("", Dir, DateOnly.FromDateTime(DateTime.Now), Array.Empty<string>()));
    }

    [Theory]
    [InlineData("Padrao/x", "svn://srv", "/Padrao/x/")]
    [InlineData("svn://srv/Padrao/x/", "svn://srv", "/Padrao/x/")]
    [InlineData("/Padrao/x", "svn://srv", "/Padrao/x/")]
    // URL completa com outro endereco do mesmo servidor (IP no lugar do nome): fica so o caminho
    [InlineData("svn://10.0.0.205/Plugin-Reforma", "svn://srvprg1.citelsoftware.com.br", "/Plugin-Reforma/")]
    [InlineData("svn://10.0.0.205:3690/Plugin-Reforma/", "svn://srvprg1.citelsoftware.com.br", "/Plugin-Reforma/")]
    [InlineData("  SVN://srv/Padrao/x  ", "", "/Padrao/x/")]
    [InlineData("svn://srv", "", "/")]
    public void NormalizeDir_adds_slashes_and_strips_base_url(string input, string baseUrl, string expected)
    {
        Assert.Equal(expected, SvnLogParser.NormalizeDir(input, baseUrl));
    }
}

public class RuleTests
{
    private static readonly List<VersionRule> Rules = AppSettings.DefaultRules();

    [Theory]
    [InlineData("379.48.2.30.72.88",    "_72_Modelo",     "48.2.30.72", "2.30.72.88")]
    [InlineData("379.48.2.30.74.74",    "_74_74_Modelo",  "48.2.30.74", "2.30.74.74")]
    [InlineData("379.48.2.30.74.111",   "_74_111_Modelo", "48.2.30.74", "2.30.74.111")]
    [InlineData("379.48.2.30.74.150",   "_74_Modelo",     "48.2.30.74", "2.30.74.150")]
    [InlineData("379.48.2.30.74.152",   "_74_Modelo",     "48.2.30.74", "2.30.74.152")] // regra padrao
    public void Resolve_matches_the_rules_of_the_delphi_app(string version, string template, string file, string product)
    {
        var r = JobPreparer.Resolve(version, Rules);
        Assert.Equal(template, r.TemplateJob);
        Assert.Equal(file, r.FileVersion);
        Assert.Equal(product, r.ProductVersion);
    }

    [Fact]
    public void CopyDirectory_replaces_markers_only_in_text_scripts()
    {
        var root = Path.Combine(Path.GetTempPath(), "monitorsvn-test-" + Guid.NewGuid().ToString("N"));
        var src = Path.Combine(root, "src");
        var dst = Path.Combine(root, "dst");
        Directory.CreateDirectory(Path.Combine(src, "sub"));
        File.WriteAllText(Path.Combine(src, "build.bat"), "set V=releaseversion FILE=fileversion PROD=productversion", System.Text.Encoding.Latin1);
        File.WriteAllText(Path.Combine(src, "sub", "nota.txt"), "versao RELEASEVERSION", System.Text.Encoding.Latin1);
        File.WriteAllText(Path.Combine(src, "dados.xml"), "releaseversion", System.Text.Encoding.Latin1);

        try
        {
            JobPreparer.CopyDirectory(src, dst, new[] { ("releaseversion", "R1"), ("fileversion", "F1"), ("productversion", "P1") });

            Assert.Equal("set V=R1 FILE=F1 PROD=P1", File.ReadAllText(Path.Combine(dst, "build.bat")));
            Assert.Equal("versao R1", File.ReadAllText(Path.Combine(dst, "sub", "nota.txt")));
            Assert.Equal("releaseversion", File.ReadAllText(Path.Combine(dst, "dados.xml"))); // .xml nao e alterado
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
