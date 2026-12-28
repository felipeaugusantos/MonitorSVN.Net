using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class ScriptsViewTests
{
    private static DbSchema Db()
    {
        var s = new DbSchema();
        s.Add("T", "A", "int");
        return s;
    }

    [Fact]
    public void Next_step_follows_the_flow()
    {
        Assert.Equal(NextAction.PickVersions, ScriptsView.Next(0, false, false, 0, false).Action);
        var noDb = ScriptsView.Next(2, false, false, 0, false);
        Assert.Equal((1, NextAction.Scan), (noDb.Index, noDb.Action));
        Assert.Equal(2, ScriptsView.Next(2, true, false, 0, false).Index);
        var gen = ScriptsView.Next(2, true, true, 5, false);
        Assert.Equal((3, NextAction.Generate, "Gerar .sql único (5)"), (gen.Index, gen.Action, gen.Text));
        Assert.Equal(NextAction.Scan, ScriptsView.Next(2, true, true, 0, false).Action);
        var mark = ScriptsView.Next(2, true, true, 5, true);
        Assert.Equal((4, NextAction.MarkRun), (mark.Index, mark.Action));
    }

    [Fact]
    public void Versions_are_ordered_numerically_newest_first()
    {
        var o = ScriptsView.OrderVersions(new[] { "48.2.9", "48.2.30.72", "48.2.30", "47.9.1", "Descontinuada" });
        Assert.Equal(new[] { "48.2.30.72", "48.2.30", "48.2.9", "47.9.1", "Descontinuada" }, o);
    }

    [Fact]
    public void Version_filter_and_counter()
    {
        Assert.True(ScriptsView.VersionMatches("48.2.30.72", " 30. "));
        Assert.False(ScriptsView.VersionMatches("48.2.30.72", "99"));
        Assert.True(ScriptsView.VersionMatches("x", ""));
        Assert.Equal("3 de 12 marcada(s)", ScriptsView.VersionCounter(3, 12));
    }

    [Fact]
    public void Card_summary_uses_singular_and_plural()
    {
        Assert.Equal("1 script · 1 comando", ScriptsView.CardSummary(1, 1));
        Assert.Equal("3 scripts · 8 comandos", ScriptsView.CardSummary(3, 8));
    }

    [Fact]
    public void Pending_commands_count_only_what_still_runs()
    {
        var row = new ScriptRow("v", "S1.sql", 1, "p", 1, false)
        {
            Check = ScriptChecker.Check("ALTER TABLE T ADD A INT;\nALTER TABLE T ADD B INT;\nUPDATE T SET A=1 WHERE B=2;", Db())
        };
        Assert.Equal(2, ScriptsView.PendingCommands(row));   // B falta; UPDATE nao da para conferir; A existe
        Assert.Single(ScriptsView.ToRun(row.Check!, false));
        Assert.Equal(2, ScriptsView.ToRun(row.Check!, true).Count);
        Assert.Equal(2, row.PendingCommands);
        Assert.Equal(0, ScriptsView.PendingCommands(row with { Duplicate = true }));
    }

    [Fact]
    public void Conference_text_shows_expected_and_found()
    {
        var db = new DbSchema();
        db.Add("T", "A", "varchar(10)");
        var check = ScriptChecker.Check("ALTER TABLE T ADD A INT;", db);
        var text = ScriptsView.ConferenceText(check);
        Assert.Contains("Esperado:", text);
        Assert.Contains("Encontrado:", text);
        Assert.Contains("varchar", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Nada diverge", ScriptsView.ConferenceText(ScriptChecker.Check("ALTER TABLE T ADD A INT;", Db())));
    }

    [Fact]
    public void Preview_stats_count_commands_and_destructive_ones()
    {
        var (c, d) = ScriptsView.PreviewStats("-- x\nUSE db;\nALTER TABLE T ADD B INT;\nDROP TABLE X;\n# nota\nDELETE FROM Y WHERE a=1;\n");
        Assert.Equal((4, 2), (c, d));
        Assert.Equal("db · 4 comando(s) · ⚠ 2 destrutivo(s)", ScriptsView.PreviewTitle("db", 4, 2));
        Assert.Equal("sem banco · 1 comando(s)", ScriptsView.PreviewTitle(null, 1, 0));
    }

    [Fact]
    public void Elapsed_formats_minutes_and_hours()
    {
        Assert.Equal("00:07", ScriptsView.Elapsed(TimeSpan.FromSeconds(7)));
        Assert.Equal("1:02:03", ScriptsView.Elapsed(new TimeSpan(1, 2, 3)));
    }
}
