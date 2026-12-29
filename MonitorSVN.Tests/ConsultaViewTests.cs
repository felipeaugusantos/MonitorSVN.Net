using MonitorSVN.Models;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class ConsultaViewTests
{
    private static SvnCommitRow Row(long rev, string author = "ana", string versions = "379.48.2.30.74.150.100.C", string msg = "ajuste", string kind = "",
        DateTime? when = null, params string[] paths) =>
        new(rev, when ?? new DateTime(2026, 12, 29, 8, 0, 0), author, versions, msg, paths.Length == 0 ? new[] { "M /Padrao/x/a.dpk" } : paths) { MonitorKind = kind };

    [Fact]
    public void Parse_reads_operators_quotes_and_free_text()
    {
        var s = SearchSpec.Parse("frete autor:felipe versão:379.48 arquivo:.dpk msg:\"novo frete\" rev:510000-510500");
        Assert.Equal("frete", s.Free);
        Assert.Equal("felipe", s.Author);
        Assert.Equal("379.48", s.Version);
        Assert.Equal(".dpk", s.File);
        Assert.Equal("novo frete", s.Message);
        Assert.Equal((510000L, 510500L), (s.RevFrom!.Value, s.RevTo!.Value));
        Assert.Equal(5, s.Tokens.Count);
        Assert.Equal("frete", s.ServerText);
    }

    [Fact]
    public void Server_text_falls_back_to_author_message_or_file_and_never_to_version()
    {
        Assert.Equal("felipe", SearchSpec.Parse("autor:felipe versao:3").ServerText);
        Assert.Equal("ddl", SearchSpec.Parse("msg:ddl").ServerText);
        Assert.Null(SearchSpec.Parse("versao:379").ServerText);
        Assert.Equal("507109", SearchSpec.Parse("507109").ServerText);
    }

    [Theory]
    [InlineData("rev:510000", 510000, 510000)]
    [InlineData("rev:r510000-r510500", 510000, 510500)]
    [InlineData("rev:510500-510000", 510000, 510500)]
    public void Revision_ranges_accept_one_number_a_range_or_a_reversed_range(string text, long from, long to)
    {
        var s = SearchSpec.Parse(text);
        Assert.Equal(from, s.RevFrom);
        Assert.Equal(to, s.RevTo);
        Assert.True(s.IsRange);
    }

    [Fact]
    public void Unknown_keys_and_empty_values_stay_free_text()
    {
        var s = SearchSpec.Parse("http://x autor: rev:abc cor:azul");
        Assert.False(s.HasOperators);
        Assert.Equal("http://x autor: rev:abc cor:azul", s.Free);
    }

    [Fact]
    public void Removing_and_replacing_operators_rewrites_the_field()
    {
        var spec = SearchSpec.Parse("frete autor:felipe arquivo:.dpk");
        Assert.Equal("frete arquivo:.dpk", SearchSpec.Without("frete autor:felipe arquivo:.dpk", spec.Tokens[0]));
        Assert.Equal("frete arquivo:.dpk autor:ana", SearchSpec.With("frete autor:felipe arquivo:.dpk", "autor", "ana"));
        Assert.Equal("autor:\"ana maria\"", SearchSpec.With("", "autor", "ana maria"));
        Assert.Equal("frete", SearchSpec.With("frete autor:x", "autor", ""));
    }

    [Fact]
    public void Local_filter_applies_every_operator_together()
    {
        var spec = SearchSpec.Parse("autor:AN versao:.100 msg:AJUS arquivo:a.dpk rev:100-200");
        Assert.True(ConsultaView.Matches(Row(150), spec));
        Assert.False(ConsultaView.Matches(Row(150, author: "joao"), spec));
        Assert.False(ConsultaView.Matches(Row(150, versions: "379.48.2.30.74.150.45.C"), spec));
        Assert.False(ConsultaView.Matches(Row(150, paths: "M /Padrao/outro.pas"), spec));
        Assert.False(ConsultaView.Matches(Row(201), spec));
        Assert.True(ConsultaView.Matches(Row(1), SearchSpec.Empty));
    }

    [Fact]
    public void Status_counts_follow_the_monitor_order_and_skip_empty_ones()
    {
        var rows = new[] { Row(1, kind: "ok"), Row(2, kind: "err"), Row(3, kind: "ok"), Row(4, kind: "none") };
        var counts = ConsultaView.StatusCounts(rows);
        Assert.Equal(new[] { "err", "ok", "none" }, counts.Select(c => c.Kind));
        Assert.Equal(new[] { 1, 2, 1 }, counts.Select(c => c.Count));
        Assert.Equal("Fora do monitor", ConsultaView.KindLabel("none"));
        Assert.Empty(ConsultaView.StatusCounts(new[] { Row(1) }));   // sem lista do monitor: sem chips
    }

    [Fact]
    public void Headline_and_highlights_summarise_the_result()
    {
        var rows = new[]
        {
            Row(1, "ana", kind: "err", when: new DateTime(2026, 12, 20, 9, 0, 0)), Row(2, "ana", kind: "ok"), Row(3, "bia", versions: "379.1.1.1.1.1", kind: "none"),
        };
        var h = ConsultaView.Headline(rows);
        Assert.StartsWith("3 commits de 2 autores em 2 versões, de 20/12 a 29/12", h);
        Assert.Contains("1 com erro no monitor", h);
        Assert.Contains("1 fora do monitor", h);
        var marks = ConsultaView.Highlights(rows);
        Assert.Contains(marks, m => m.Type == "author" && m.Value == "ana");
        Assert.Contains(marks, m => m.Type == "version" && m.Value == "379.48.2.30.74.150.100.C");
        Assert.Contains(marks, m => m.Type == "kind" && m.Value == "err");
        Assert.Contains(marks, m => m.Type == "kind" && m.Value == "none");
        Assert.Equal("", ConsultaView.Headline(Array.Empty<SvnCommitRow>()));
        Assert.StartsWith("1 commit de 1 autor em 1 versão, em 29/12", ConsultaView.Headline(new[] { Row(1) }));
    }

    [Fact]
    public void Day_labels_say_today_and_yesterday()
    {
        var today = new DateTime(2026, 12, 29);
        Assert.StartsWith("Hoje · 29/12/2026", ConsultaView.DayLabel(today.AddHours(9), today));
        Assert.StartsWith("Ontem · 28/12/2026", ConsultaView.DayLabel(today.AddDays(-1), today));
        Assert.StartsWith("20/12/2026", ConsultaView.DayLabel(today.AddDays(-9), today));
    }

    [Fact]
    public void Neighbors_are_the_closest_commits_sharing_a_version()
    {
        var rows = new[] { Row(10), Row(20, versions: "outra"), Row(30), Row(40, versions: "379.48.2.30.74.150.100.C, x"), Row(50, versions: "outra") };
        Assert.Equal(10, ConsultaView.Neighbor(rows, rows[2], older: true)!.Revision);
        Assert.Equal(40, ConsultaView.Neighbor(rows, rows[2], older: false)!.Revision);
        Assert.Null(ConsultaView.Neighbor(rows, rows[0], older: true));
        Assert.Null(ConsultaView.Neighbor(rows, Row(99, versions: ""), older: false));
    }

    [Fact]
    public void Chat_line_has_revision_version_author_time_and_first_message_line()
    {
        var r = Row(514471, "felipe.santos", msg: "erro na geração\nsegunda linha");
        Assert.Equal("r514471 · 379.48.2.30.74.150.100.C · felipe.santos · 29/12 08:00 · erro na geração", ConsultaView.ChatLine(r));
        Assert.Contains("sem versão", ConsultaView.ChatLine(Row(1, versions: "")));
        Assert.Equal(2, ConsultaView.ChatText(new[] { r, Row(1) }).Split(Environment.NewLine).Length);
    }

    [Fact]
    public void Folder_and_repo_url_helpers_cope_with_spaces_and_roots()
    {
        Assert.Equal("/Padrao/x", ConsultaView.FolderOf("/Padrao/x/a.dpk"));
        Assert.Equal("(raiz)", ConsultaView.FolderOf("a.dpk"));
        Assert.Equal("svn://h/Padrao/a%20b.dpk", ConsultaView.RepoUrl("svn://h/", "/Padrao/a b.dpk"));
        Assert.Equal("Consultando 2 de 5 (dirX)… 8 s", ConsultaView.NowText(2, 5, "/a/dirX/", 8));
    }

    [Fact]
    public void Row_helpers_for_the_table()
    {
        var r = Row(1, paths: new[] { "M /a", "A /b" });
        Assert.Equal(2, r.FileCount);
        Assert.Equal("379.48.2.30.74.150.100.C", r.FirstVersion);
        Assert.Equal("Sem versão reconhecida", Row(2, versions: "").FirstVersion);
        Assert.True(Row(3, when: DateTime.Today.AddHours(1)).IsToday);
    }

    [Fact]
    public void Favorites_and_user_are_saved_in_the_data_folder_and_tolerate_a_broken_file()
    {
        var dir = Path.Combine(Path.GetTempPath(), "consulta-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Empty(ConsultaView.LoadPrefs(dir).Favorites);
            var p = new ConsultaPrefs { Me = "felipe.santos" };
            ConsultaView.AddFavorite(p, "autor:felipe");
            ConsultaView.AddFavorite(p, "ddl");
            ConsultaView.AddFavorite(p, "AUTOR:FELIPE");   // repetido (sem diferenciar maiusculas): sobe para o topo
            Assert.True(ConsultaView.SavePrefs(dir, p));
            var back = ConsultaView.LoadPrefs(dir);
            Assert.Equal("felipe.santos", back.Me);
            Assert.Equal(new[] { "AUTOR:FELIPE", "ddl" }, back.Favorites);

            File.WriteAllText(Path.Combine(dir, ConsultaView.PrefsFile), "{ quebrado");
            Assert.Empty(ConsultaView.LoadPrefs(dir).Favorites);
            Assert.False(ConsultaView.SavePrefs(null, p));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Favorites_keep_at_most_twelve()
    {
        var p = new ConsultaPrefs();
        for (var i = 0; i < 20; i++) ConsultaView.AddFavorite(p, "b" + i);
        Assert.Equal(ConsultaView.MaxFavorites, p.Favorites.Count);
        Assert.Equal("b19", p.Favorites[0]);
    }
}
