using System.Windows;
using MonitorSVN.Models;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class ConsultaSvnUpgradeTests
{
    private const string Xml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <log>
          <logentry revision="507110"><author>ana</author><date>2026-12-10T15:30:00.000000Z</date>
            <paths>
              <path action="M" kind="file">/Fontes/379.48.2.30.74.152/src/untB.pas</path>
              <path action="A" kind="file">/Fontes/379.48.2.30.74.150/src/untA.pas</path>
            </paths>
            <msg>Corrige o calculo</msg></logentry>
        </log>
        """;

    [Fact]
    public void Rows_carry_changed_files_with_action_sorted_by_path()
    {
        var row = SvnQuery.ParseRows(Xml, "/Fontes/").Single();
        Assert.Equal(2, row.Paths!.Count);
        Assert.StartsWith("A /Fontes/379.48.2.30.74.150", row.Paths[0]);
        Assert.StartsWith("M /Fontes/379.48.2.30.74.152", row.Paths[1]);
        Assert.Contains(Environment.NewLine, row.FilesText);
    }

    [Fact]
    public void Merge_unions_the_paths_of_the_same_revision()
    {
        var a = new SvnCommitRow(5, DateTime.Now, "ana", "v1", "m", ["M /a/x"]);
        var b = new SvnCommitRow(5, DateTime.Now, "ana", "v2", "m", ["M /a/x", "A /b/y"]);
        var merged = SvnQuery.Merge([[a], [b]], 10).Single();
        Assert.Equal(["M /a/x", "A /b/y"], merged.Paths);
        Assert.Equal(["v1", "v2"], merged.VersionList);
    }

    [Fact]
    public void Version_counts_order_by_frequency_then_name()
    {
        var rows = new[]
        {
            new SvnCommitRow(1, DateTime.Now, "a", "v2, v1", ""), new SvnCommitRow(2, DateTime.Now, "a", "v1", ""),
            new SvnCommitRow(3, DateTime.Now, "a", "", ""),
        };
        Assert.Equal([("v1", 2), ("v2", 1)], SvnQuery.VersionCounts(rows));
    }

    [Fact]
    public void When_text_today_yesterday_or_date()
    {
        var today = new DateTime(2026, 12, 28, 10, 0, 0);
        Assert.Equal("hoje 09:05", SvnCommitRow.When(new DateTime(2026, 12, 28, 9, 5, 0), today));
        Assert.Equal("ontem 14:32", SvnCommitRow.When(new DateTime(2026, 12, 27, 14, 32, 0), today));
        Assert.Equal("23/12 14:32", SvnCommitRow.When(new DateTime(2026, 12, 23, 14, 32, 0), today));
    }

    [Fact]
    public void Window_builds_and_shows_in_the_initial_state()
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var w = new ConsultaSvnWindow(null!, new AppSettings());
                w.Measure(new Size(1100, 700));
                w.Arrange(new Rect(0, 0, 1100, 700));
                w.UpdateLayout();
                Assert.Equal("Consulta SVN", w.Title);
                w.ShowActivated = false;
                w.Show();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                w.Close();
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }
}
