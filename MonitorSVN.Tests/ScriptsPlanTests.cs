using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class ScriptsPlanTests
{
    private static ScriptRow Row(string version, string name, int number, string sql, DbSchema? schema = null)
    {
        var r = new ScriptRow(version, name, sql.Length, @"C:\x\" + version + "\\" + name, number, false) { Database = "BANCO" };
        r.Check = ScriptChecker.Check(sql, schema ?? new DbSchema());
        return r;
    }

    [Fact]
    public void Queue_runs_older_versions_first_then_by_number()
    {
        var a = Row("48.2.30.72", "SCRIPT_30.sql", 30, "CREATE TABLE A1 (X INT);");
        var b = Row("48.2.30.70", "SCRIPT_90.sql", 90, "CREATE TABLE B1 (X INT);");
        var c = Row("48.2.30.70", "SCRIPT_10.sql", 10, "CREATE TABLE C1 (X INT);");
        var q = ScriptsPlan.RunQueue(new[] { a, b, c });
        Assert.Equal(new[] { "SCRIPT_10.sql", "SCRIPT_90.sql", "SCRIPT_30.sql" }, q.Select(r => r.Name));
    }

    [Fact]
    public void A_script_that_creates_a_table_goes_before_the_script_that_uses_it()
    {
        var user = Row("1.1", "SCRIPT_10.sql", 10, "ALTER TABLE PEDIDO ADD COLUMN Z INT;");
        var maker = Row("1.1", "SCRIPT_20.sql", 20, "CREATE TABLE PEDIDO (ID INT);");
        var deps = ScriptsPlan.Dependencies(new[] { user, maker });
        var d = Assert.Single(ScriptsPlan.DependenciesOf(deps, user));
        Assert.Equal(("PEDIDO", "SCRIPT_20.sql"), (d.Table, d.CreatedBy));
        Assert.Empty(ScriptsPlan.DependenciesOf(deps, maker));
        Assert.Contains("Rode antes: SCRIPT_20.sql (cria PEDIDO)", ScriptsPlan.DependencyText(new[] { d }));
        Assert.Equal(new[] { "SCRIPT_20.sql", "SCRIPT_10.sql" }, ScriptsPlan.RunQueue(new[] { user, maker }).Select(r => r.Name));
    }

    [Fact]
    public void Queue_skips_scripts_with_nothing_left()
    {
        var schema = new DbSchema();
        schema.Add("T", "A", "int");
        var done = Row("1", "SCRIPT_1.sql", 1, "ALTER TABLE T ADD COLUMN A INT;", schema);
        var dup = new ScriptRow("1", "SCRIPT_2.sql", 1, @"C:\y", 2, true);
        Assert.Empty(ScriptsPlan.RunQueue(new[] { done, dup }));
        Assert.Equal("Nada na fila", ScriptsPlan.QueueProgress(0, 0));
        Assert.Equal("7 de 23", ScriptsPlan.QueueProgress(7, 23));
    }

    [Fact]
    public void Scan_delta_counts_new_applied_and_changed()
    {
        var before = new Dictionary<string, string> { ["v|A|1"] = "Rodar", ["v|B|1"] = "Rodar", ["v|C|1"] = "Divergente", ["v|D|1"] = "Rodar" };
        var now = new Dictionary<string, string> { ["v|A|1"] = "Já aplicado", ["v|B|1"] = "Rodar", ["v|C|1"] = "Rodar", ["v|E|1"] = "Rodar" };
        var d = ScriptsPlan.Compare(before, now);
        Assert.Equal((1, 1, 1, 1, 4), (d.New, d.Gone, d.NowApplied, d.Changed, d.Total));
        var text = ScriptsPlan.DeltaText(d, TimeSpan.FromMinutes(12));
        Assert.Contains("há 12 min", text);
        Assert.Contains("1 novo(s)", text);
        Assert.Contains("nada mudou", ScriptsPlan.DeltaText(ScriptsPlan.Compare(now, now), TimeSpan.Zero));
    }

    [Fact]
    public void Remaining_time_is_estimated_from_the_pace()
    {
        Assert.Equal("", ScriptsPlan.Remaining(0, 40, TimeSpan.FromSeconds(5)));
        Assert.Equal("~25 s restantes", ScriptsPlan.Remaining(12, 37, TimeSpan.FromSeconds(12)));
        Assert.Equal("~5 min restantes", ScriptsPlan.Remaining(10, 160, TimeSpan.FromSeconds(20)));
        Assert.Equal("", ScriptsPlan.Remaining(40, 40, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void Sets_are_saved_by_name_and_replace_the_same_name()
    {
        var sets = new Dictionary<string, Dictionary<string, string>>();
        ScriptsPlan.SaveSet(sets, " Fechamento ", new[] { ("1.1", "BANCO_A"), ("1.2", "") });
        ScriptsPlan.SaveSet(sets, "fechamento", new[] { ("1.3", "BANCO_C") });
        ScriptsPlan.SaveSet(sets, "  ", new[] { ("9", "") });
        var set = Assert.Single(sets);
        Assert.Equal("fechamento", set.Key);
        Assert.Equal("BANCO_C", set.Value["1.3"]);
    }

    [Fact]
    public void Search_parses_operators_and_free_text()
    {
        var s = ScriptsPlan.ParseSearch("2856 tabela:PEDIDO situação:divergente banco:\"AUTCOM 1\" texto:DROP versão:48.2");
        Assert.Equal(new[] { "2856" }, s.Free);
        Assert.Equal(new[] { "PEDIDO" }, s.Tables);
        Assert.Equal(new[] { "divergente" }, s.Statuses);
        Assert.Equal(new[] { "AUTCOM 1" }, s.Databases);
        Assert.Equal(new[] { "DROP" }, s.Texts);
        Assert.Equal(new[] { "48.2" }, s.Versions);
        Assert.True(s.NeedsText);
        Assert.True(ScriptsPlan.ParseSearch("  ").IsEmpty);
        Assert.Equal(new[] { "x" }, ScriptsPlan.ParseSearch("situacao:x").Statuses);
    }

    [Fact]
    public void Search_matches_all_terms()
    {
        var r = Row("48.2", "SCRIPT_2856.sql", 2856, "ALTER TABLE PEDIDO ADD COLUMN Z INT;");
        Assert.True(ScriptsPlan.Matches(r, ScriptsPlan.ParseSearch("2856 tabela:pedido banco:banco"), null));
        Assert.False(ScriptsPlan.Matches(r, ScriptsPlan.ParseSearch("tabela:CLIENTE"), null));
        Assert.False(ScriptsPlan.Matches(r, ScriptsPlan.ParseSearch("texto:DROP"), null));
        Assert.True(ScriptsPlan.Matches(r, ScriptsPlan.ParseSearch("texto:DROP"), "x\nDROP TABLE A;"));
        Assert.False(ScriptsPlan.Matches(r, ScriptsPlan.ParseSearch("texto:DROP"), "nada"));
        Assert.Equal("DROP TABLE A;", ScriptsPlan.Snippet("x\n  DROP TABLE A;\ny", "drop"));
        Assert.Equal("", ScriptsPlan.Snippet("abc", "zzz"));
    }

    [Fact]
    public void Group_properties_and_main_table()
    {
        var r = Row("1", "SCRIPT_1.sql", 1, "ALTER TABLE PEDIDO ADD COLUMN A INT;\nALTER TABLE PEDIDO ADD COLUMN B INT;\nALTER TABLE CLIENTE ADD COLUMN C INT;");
        Assert.Equal("PEDIDO", r.MainTable);
        Assert.Equal("BANCO", r.DatabaseText);
        Assert.Equal(nameof(ScriptRow.Status), ScriptsPlan.GroupProperty(2));
        Assert.Null(ScriptsPlan.GroupProperty(0));
        Assert.Equal("Versão 1.1 — 3 scripts", ScriptsPlan.GroupHeader(1, "1.1", 3));
        Assert.Equal("(nenhuma) — 1 script", ScriptsPlan.GroupHeader(4, "", 1));
        Assert.Equal("(sem banco)", new ScriptRow("v", "n", 1, "p", 1, false).DatabaseText);
    }

    [Fact]
    public void Empty_text_guides_the_next_step()
    {
        Assert.Contains("Varrendo", ScriptsPlan.EmptyText(false, 0, 0, true));
        Assert.Contains("Varrer (F5)", ScriptsPlan.EmptyText(false, 0, 0, false));
        Assert.Contains("SCRIPTS", ScriptsPlan.EmptyText(true, 0, 0, false));
        Assert.Contains("Limpar filtros", ScriptsPlan.EmptyText(true, 5, 0, false));
        Assert.Equal("", ScriptsPlan.EmptyText(true, 5, 2, false));
    }

    private const string Sql =
        "USE `B`;\r\n\r\n-- ===== SCRIPT_1.sql (versao 1): 2 de 2 comando(s) =====\r\nALTER TABLE A ADD COLUMN X INT;\r\n-- ATENCAO: apaga\r\nDROP TABLE OLD1;\r\n\r\n" +
        "-- ===== SCRIPT_2.sql (versao 1): 1 de 1 comando(s) =====\r\nINSERT INTO A VALUES (1);\r\n";

    [Fact]
    public void Preview_is_split_by_script_with_counts()
    {
        var sections = ScriptsPlan.PreviewSections(Sql);
        Assert.Equal(2, sections.Count);
        Assert.Equal((2, 1), (sections[0].Commands, sections[0].Destructive));
        Assert.StartsWith("SCRIPT_1.sql", sections[0].Title);
        var counts = ScriptsPlan.VerbCounts(Sql);
        Assert.Contains(("DROP", 1), counts);
        Assert.Contains(("INSERT", 1), counts);
        Assert.Equal("1 ALTER · 1 DROP · 1 INSERT", ScriptsPlan.VerbText(counts));
    }

    [Fact]
    public void Only_destructive_keeps_drop_truncate_delete()
    {
        var text = ScriptsPlan.OnlyDestructive(Sql);
        Assert.Contains("DROP TABLE OLD1;", text);
        Assert.DoesNotContain("ALTER TABLE A", text);
        Assert.DoesNotContain("INSERT", text);
        Assert.Contains("Nenhum comando destrutivo", ScriptsPlan.OnlyDestructive("-- ===== S =====\r\nALTER TABLE A ADD COLUMN X INT;\r\n"));
    }
}
