using DdlMonitor.Parsing;

namespace DdlMonitor.Tests;

public class DdlParserTests
{
    private const string Req474378 = @"
CREATE TABLE TCOCMD(
  TCM_ARQUIV VARCHAR(90) NOT NULL ,
  TCM_ARQREL VARCHAR(90) DEFAULT NULL,
  TCM_DESCRI VARCHAR(300) DEFAULT NULL,
  TCM_COMAND LONGTEXT DEFAULT NULL
) ENGINE=INNODB CHARSET=LATIN1;

ALTER TABLE TCOCMD
  ADD UNIQUE INDEX IDX_TCOCMD_02(TCM_ARQUIV,TCM_ARQREL);
CREATE TABLE DEL_TCOCMD(
  TCM_ARQUIV VARCHAR(90) NOT NULL ,
  OPEDEL varchar(50) default NULL
) ENGINE=INNODB CHARSET=LATIN1;";

    [Fact]
    public void Real_example_creates_two_tables_and_one_unique_index()
    {
        var r = DdlParser.Parse(Req474378);
        Assert.Equal(3, r.Count);
        Assert.Equal((ObjectKind.Table, "TCOCMD"), (r[0].Kind, r[0].Name));
        Assert.Equal(ObjectKind.Index, r[1].Kind);
        Assert.Equal("TCOCMD", r[1].Table);
        Assert.Equal("IDX_TCOCMD_02", r[1].Name);
        Assert.True(r[1].Unique);
        Assert.Equal(["TCM_ARQUIV", "TCM_ARQREL"], r[1].Columns);
        Assert.Equal((ObjectKind.Table, "DEL_TCOCMD"), (r[2].Kind, r[2].Name));
    }

    [Fact]
    public void Single_add_column_with_after_ignores_after_and_default()
    {
        var r = DdlParser.Parse("ALTER TABLE REFPRE ADD ITE_PRECOM decimal(12,4) DEFAULT NULL AFTER ITE_COMTB1;");
        var c = Assert.Single(r);
        Assert.Equal(ObjectKind.Column, c.Kind);
        Assert.Equal("REFPRE", c.Table);
        Assert.Equal("ITE_PRECOM", c.Name);
        Assert.Equal("decimal(12,4)", c.Type);
    }

    [Fact]
    public void Add_with_parentheses_lists_every_column()
    {
        var r = DdlParser.Parse(@"ALTER TABLE REFPRE ADD (ITE_PREDOL char(1) DEFAULT NULL,
  ITE_ICMENT decimal(12,2) DEFAULT NULL,
  REF_CODOPE char(3) DEFAULT NULL);");
        Assert.Equal(["ITE_PREDOL", "ITE_ICMENT", "REF_CODOPE"], r.Select(x => x.Name));
        Assert.All(r, x => Assert.Equal(ObjectKind.Column, x.Kind));
        Assert.Equal(["char(1)", "decimal(12,2)", "char(3)"], r.Select(x => x.Type));
    }

    [Fact]
    public void Several_add_clauses_in_one_alter()
    {
        var r = DdlParser.Parse("ALTER TABLE T ADD COLUMN A int, ADD B varchar(10), ADD INDEX IDX_B (B);");
        Assert.Equal([ObjectKind.Column, ObjectKind.Column, ObjectKind.Index], r.Select(x => x.Kind));
        Assert.Equal(["A", "B", "IDX_B"], r.Select(x => x.Name));
    }

    [Fact]
    public void Comments_and_semicolons_inside_strings_are_respected()
    {
        var r = DdlParser.Parse(@"
-- ALTER TABLE X ADD FOO int;
/* CREATE TABLE FANTASMA (A int); */
ALTER TABLE T ADD COL1 varchar(5) COMMENT 'a;b -- c';
# CREATE TABLE OUTRA (A int);
");
        var c = Assert.Single(r);
        Assert.Equal("COL1", c.Name);
    }

    [Fact]
    public void Unknown_command_is_unverifiable_and_does_not_stop_the_others()
    {
        var r = DdlParser.Parse("INSERT INTO X VALUES (1);\nCREATE TABLE Y (A int);\nDROP TABLE Z;");
        Assert.Equal([ObjectKind.Unverifiable, ObjectKind.Table, ObjectKind.Unverifiable], r.Select(x => x.Kind));
        Assert.NotNull(r[0].Reason);
    }

    [Fact]
    public void Modify_and_change_carry_the_expected_type()
    {
        var r = DdlParser.Parse("ALTER TABLE T MODIFY COLUMN A VARCHAR (100) NOT NULL;\nALTER TABLE T CHANGE OLDC NEWC int unsigned DEFAULT 0;");
        Assert.Equal(ObjectKind.ModifyColumn, r[0].Kind);
        Assert.Equal(("A", "varchar(100)"), (r[0].Name, r[0].Type));
        Assert.Equal(("NEWC", "OLDC", "int unsigned"), (r[1].Name, r[1].OldName, r[1].Type));
    }

    [Fact]
    public void Create_index_statement()
    {
        var r = DdlParser.Parse("CREATE UNIQUE INDEX idx_a ON `t`(a, b(10) DESC);");
        var i = Assert.Single(r);
        Assert.Equal((ObjectKind.Index, "T", "IDX_A", true), (i.Kind, i.Table, i.Name, i.Unique));
        Assert.Equal(["A", "B"], i.Columns);
    }

    [Fact]
    public void Primary_key_and_drop_are_unverifiable()
    {
        var r = DdlParser.Parse("ALTER TABLE T ADD PRIMARY KEY (A);\nALTER TABLE T DROP COLUMN B;");
        Assert.All(r, x => Assert.Equal(ObjectKind.Unverifiable, x.Kind));
    }

    [Fact]
    public void Names_are_case_insensitive_and_backticks_removed()
    {
        var r = DdlParser.Parse("create table `tcocmd` (a int);");
        Assert.Equal("TCOCMD", Assert.Single(r).Name);
    }

    [Fact]
    public void Empty_script_has_no_objects() => Assert.Empty(DdlParser.Parse("  -- so comentario\n"));
}
