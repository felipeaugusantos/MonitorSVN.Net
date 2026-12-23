using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class DiarioRequirementsTests
{
    private static DiarioField F(string table, string col, int op = 100, string type = "VARCHAR", string size = "30", bool notNull = false, string def = "", int req = 1, string? old = null) =>
        new(req, table, col, old, type, size, notNull, def, false, false, op, 2);

    private static DbSchema Schema()
    {
        var s = new DbSchema();
        s.Add("CADCLI", "CLI_NOME", "varchar(40)");
        return s;
    }

    [Fact]
    public void Builds_the_same_add_column_as_the_diary()
    {
        Assert.Equal("ALTER TABLE CADCLI ADD CLI_X VARCHAR(30) DEFAULT NULL;", DiarioChecker.Command(F("CADCLI", "CLI_X")));
        Assert.Equal("ALTER TABLE CADCLI ADD CLI_Y INT NOT NULL DEFAULT 0;", DiarioChecker.Command(F("CADCLI", "CLI_Y", type: "INT", size: "", notNull: true, def: "0")));
        Assert.Equal("ALTER TABLE CADCLI CHANGE A B DATE DEFAULT NULL;", DiarioChecker.Command(F("CADCLI", "B", 300, "DATE", "", old: "A")));
        Assert.Equal("ALTER TABLE CADCLI DROP CLI_X;", DiarioChecker.Command(F("CADCLI", "CLI_X", 400)));
    }

    [Fact]
    public void Classifies_missing_existing_and_absent_table()
    {
        var c = DiarioChecker.Check(new[] { F("CADCLI", "CLI_NOME"), F("CADCLI", "CLI_NOVO"), F("OUTRA", "X"), F("CADCLI", "CLI_NOME", 200) }, Schema());
        Assert.Equal(new[] { DiarioState.Exists, DiarioState.Missing, DiarioState.TableAbsent, DiarioState.NotChecked }, c.Select(x => x.State));
        var text = DiarioChecker.Commands(c, "48.2.30.72", "BANCO");
        Assert.Contains("ALTER TABLE CADCLI ADD CLI_NOVO", text);
        Assert.DoesNotContain("ADD CLI_NOME", text);
        Assert.Contains("A tabela OUTRA não existe", text);
        Assert.Contains("1 campo(s) novo(s) faltam", DiarioChecker.Summary(c, "48.2.30.72", "BANCO"));
    }
}
