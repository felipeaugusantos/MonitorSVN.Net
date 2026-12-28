using System.Windows;
using MonitorSVN.Models;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class SvnViewTests
{
    private static SvnCommitRow Row(long rev, string day, string author = "ana", string versions = "v1", string msg = "Ajuste", params string[] paths) =>
        new(rev, DateTime.Parse(day + " 10:00"), author, versions, msg, paths);

    [Fact]
    public void Files_are_split_into_action_and_path_with_a_summary()
    {
        var files = SvnView.ParseFiles(new[] { "M /trunk/a.cs", "A /trunk/b.cs", "M /trunk/c.cs", "D /trunk/d.cs", "/sem/acao" });
        Assert.Equal(new FileChange("M", "/trunk/a.cs"), files[0]);
        Assert.Equal("", files[4].Action);
        Assert.Equal("/sem/acao", files[4].Path);
        Assert.Equal("1 adicionado, 2 modificados, 1 apagado", SvnView.FilesSummary(files));
        Assert.Equal(2, SvnView.FilterFiles(files, "/TRUNK/b").Count + 1);
        Assert.Empty(SvnView.ParseFiles(null));
    }

    [Fact]
    public void Matches_looks_at_message_author_versions_revision_and_paths()
    {
        var r = Row(507110, "2026-12-10", "Ana", "v8.1", "Corrige DDL", "M /trunk/Fechamento.cs");
        Assert.True(SvnView.Matches(r, ""));
        Assert.True(SvnView.Matches(r, "ddl"));
        Assert.True(SvnView.Matches(r, "ANA"));
        Assert.True(SvnView.Matches(r, "v8.1"));
        Assert.True(SvnView.Matches(r, "50711"));
        Assert.True(SvnView.Matches(r, "fechamento"));
        Assert.False(SvnView.Matches(r, "inexistente"));
    }

    [Fact]
    public void Authors_are_counted_most_active_first()
    {
        var rows = new[] { Row(1, "2026-12-01", "bia"), Row(2, "2026-12-01", "ana"), Row(3, "2026-12-02", "ANA") };
        var a = SvnView.AuthorCounts(rows);
        Assert.Equal(("ana", 2), a[0]);
        Assert.Equal(("bia", 1), a[1]);
    }

    [Fact]
    public void Activity_is_daily_for_short_spans_with_empty_days_and_weekly_for_long_ones()
    {
        var daily = SvnView.Activity(new[] { Row(1, "2026-12-01"), Row(2, "2026-12-01"), Row(3, "2026-12-04") });
        Assert.Equal(4, daily.Count);
        Assert.Equal(new[] { 2, 0, 0, 1 }, daily.Select(b => b.Count));
        var weekly = SvnView.Activity(new[] { Row(1, "2026-01-01"), Row(2, "2026-12-01") });
        Assert.All(weekly, b => Assert.Equal(6, (b.End - b.Start).Days));
        Assert.Equal(2, weekly.Sum(b => b.Count));
        Assert.Empty(SvnView.Activity(Array.Empty<SvnCommitRow>()));
    }

    private static LogEntry Entry(string rev, BuildStatus st, bool ddl = false) => new() { Revision = rev, Status = st, PendingDdlTip = ddl ? "req 1" : "" };

    [Fact]
    public void Monitor_status_uses_the_most_urgent_status_and_flags_ddl()
    {
        Assert.Equal(("Fora do monitor", "none"), SvnView.MonitorStatus(Array.Empty<LogEntry>()));
        Assert.Equal(("Erro", "err"), SvnView.MonitorStatus(new[] { Entry("1", BuildStatus.Generated), Entry("1", BuildStatus.Error) }));
        Assert.Equal(("Pendente", "warn"), SvnView.MonitorStatus(new[] { Entry("1", BuildStatus.Pending) }));
        Assert.Equal(("Gerado · DDL!", "ok"), SvnView.MonitorStatus(new[] { Entry("1", BuildStatus.Generated, ddl: true) }));
        Assert.Equal(("Ignorado", "neutral"), SvnView.MonitorStatus(new[] { Entry("1", BuildStatus.Ignored) }));
    }

    [Fact]
    public void WithMonitor_matches_by_revision_even_with_an_r_prefix()
    {
        var rows = SvnView.WithMonitor(new[] { Row(10, "2026-12-01"), Row(11, "2026-12-01") }, new[] { Entry("r10", BuildStatus.Error) });
        Assert.Equal("Erro", rows[0].MonitorText);
        Assert.Equal("Fora do monitor", rows[1].MonitorText);
        Assert.Equal("Erro", SvnView.WithMonitor(rows, new[] { Entry("10", BuildStatus.Error) })[0].MonitorText);
    }

    [Fact]
    public void Copy_texts_and_csv_are_built_from_the_rows()
    {
        var rows = new[] { Row(2, "2026-12-02", "ana", "v1", "Primeira; linha\nsegunda", "M /a", "A /b"), Row(1, "2026-12-01", "bia", "", "Outra") };
        Assert.Equal("2, 1", SvnView.RevisionsText(rows));
        var lines = SvnView.RowsText(rows).Split(Environment.NewLine);
        Assert.Equal(2, lines.Length);
        Assert.Contains("r1 | 01/12/2026 10:00 | bia | sem versão | Outra", lines[1]);
        var csv = SvnView.ToCsv(rows);
        Assert.StartsWith("Revisão;Data;Hora;Autor;Versão;Mensagem;Arquivos", csv);
        Assert.Contains("\"Primeira; linha\nsegunda\"", csv);
        Assert.Contains("M /a | A /b", csv);
        Assert.Equal(3, csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);   // cabecalho + 2 linhas (uma delas com quebra dentro de aspas)
    }

    [Fact]
    public void Load_more_steps_up_to_a_thousand()
    {
        Assert.Equal(500, SvnView.NextLimit(200));
        Assert.Equal(1000, SvnView.NextLimit(500));
        Assert.Null(SvnView.NextLimit(1000));
    }

    [Fact]
    public void Diff_is_classified_counted_and_truncated()
    {
        const string diff = "Index: a.cs\n===================\n--- a.cs\t(revision 1)\n+++ a.cs\t(revision 2)\n@@ -1,2 +1,2 @@\n ctx\n-velho\n+novo\n+outro\nIndex: b.cs\n@@ -1 +1 @@\n-x\n+y\n";
        var d = SvnView.ParseDiff(diff);
        Assert.Equal(2, d.Files);
        Assert.Equal(3, d.Added);
        Assert.Equal(2, d.Removed);
        Assert.False(d.Truncated);
        Assert.Equal(DiffKind.File, d.Lines[0].Kind);
        Assert.Equal(DiffKind.Meta, d.Lines[2].Kind);
        Assert.Equal(DiffKind.Hunk, d.Lines[4].Kind);
        Assert.Equal(DiffKind.Context, d.Lines[5].Kind);
        var cut = SvnView.ParseDiff(diff, maxLines: 5);
        Assert.True(cut.Truncated);
        Assert.Equal(5, cut.Lines.Count);
        Assert.Equal(3, cut.Added);   // contagens valem para tudo
        Assert.Equal(0, SvnView.ParseDiff("").TotalLines);
    }

    [Fact]
    public void Highlight_splits_text_around_the_term_ignoring_case()
    {
        Assert.Equal(new[] { ("Corrige ", false), ("DDL", true), (" do banco ", false), ("ddl", true) },
            Highlight.Split("Corrige DDL do banco ddl", "ddl").ToArray());
        Assert.Equal(new[] { ("abc", false) }, Highlight.Split("abc", "  ").ToArray());
        Assert.Empty(Highlight.Split("", "x"));
    }

    [Fact]
    public void Window_with_monitor_entries_and_the_diff_window_build_and_show()
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var w = new ConsultaSvnWindow(null!, new AppSettings(), () => new[] { Entry("1", BuildStatus.Pending) }, _ => null);
                w.Measure(new Size(1100, 700));
                w.Arrange(new Rect(0, 0, 1100, 700));
                w.UpdateLayout();
                w.ShowActivated = false;
                w.Show();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                w.Close();
                var dw = new DiffWindow(null!, new AppSettings { SvnExecutable = "svn-que-nao-existe" }, Row(5, "2026-12-01"));
                dw.Measure(new Size(1000, 680));
                dw.Arrange(new Rect(0, 0, 1000, 680));
                dw.UpdateLayout();
                Assert.Contains("r5", dw.Title);
                dw.Close();
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }
}
