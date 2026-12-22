using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class ConstraintTests
{
    private const string Fk = "ALTER TABLE ARTGOR ADD CONSTRAINT FK_ARTGOR_03 FOREIGN KEY (ART_FDOAJU) REFERENCES FATDOR(AUTOINCREM) ON UPDATE CASCADE ON DELETE SET NULL;";

    private static DbSchema Db()
    {
        var s = new DbSchema();
        s.Add("ARTGOR", "ART_FDOAJU", "varchar(20)");
        s.Add("FATDOR", "AUTOINCREM", "int(11)");
        s.AddConstraint("ARTGOR", "FK_ARTGOR_03", "FOREIGN KEY");
        s.AddForeignKeyColumn("ARTGOR", "FK_ARTGOR_03", "ART_FDOAJU", "FATDOR", "AUTOINCREM", "CASCADE", "SET NULL");
        s.Add("T", "id", "int"); s.Add("T", "k", "int");
        s.AddPrimaryKeyColumn("T", "id");
        s.AddConstraint("T", "PRIMARY", "PRIMARY KEY");
        s.AddConstraint("T", "ck_pos", "CHECK");
        return s;
    }

    private static CheckedCommand One(string sql, DbSchema? schema = null) =>
        Assert.Single(ScriptChecker.Check(sql, schema ?? Db()).Commands);

    // ---------------------------------------------------------------- parser
    [Fact]
    public void Parser_reads_the_foreign_key_from_the_example()
    {
        var c = Assert.Single(SqlScriptParser.Parse(Fk));
        Assert.Equal(SqlKind.AddForeignKey, c.Kind);
        Assert.Equal("FK_ARTGOR_03", c.Name);
        Assert.Equal("ARTGOR", c.Table);
        var fk = c.ForeignKey!;
        Assert.Equal(new[] { "ART_FDOAJU" }, fk.Columns);
        Assert.Equal("FATDOR", fk.RefTable);
        Assert.Equal(new[] { "AUTOINCREM" }, fk.RefColumns);
        Assert.Equal("CASCADE", fk.OnUpdate);
        Assert.Equal("SET NULL", fk.OnDelete);
    }

    [Fact]
    public void Parser_handles_unnamed_and_multi_column_foreign_keys_and_rule_order()
    {
        var c = Assert.Single(SqlScriptParser.Parse(
            "ALTER TABLE A ADD FOREIGN KEY ix_x (`c1`, `c2`) REFERENCES `db`.`B` (`x`, `y`) ON DELETE CASCADE;"));
        Assert.Equal(SqlKind.AddForeignKey, c.Kind);
        Assert.Null(c.Name);
        Assert.Equal(new[] { "c1", "c2" }, c.ForeignKey!.Columns);
        Assert.Equal("B", c.ForeignKey.RefTable);
        Assert.Equal(new[] { "x", "y" }, c.ForeignKey.RefColumns);
        Assert.Equal("CASCADE", c.ForeignKey.OnDelete);
        Assert.Equal("", c.ForeignKey.OnUpdate);
    }

    [Theory]
    [InlineData("ALTER TABLE T ADD PRIMARY KEY (id);", SqlKind.AddPrimaryKey)]
    [InlineData("ALTER TABLE T ADD CONSTRAINT pk PRIMARY KEY (id, k);", SqlKind.AddPrimaryKey)]
    [InlineData("ALTER TABLE T ADD CONSTRAINT uq UNIQUE KEY (a);", SqlKind.CreateIndex)]
    [InlineData("ALTER TABLE T ADD CONSTRAINT uq UNIQUE (a);", SqlKind.CreateIndex)]
    [InlineData("ALTER TABLE T ADD CONSTRAINT ck_x CHECK (a > 0);", SqlKind.AddCheck)]
    [InlineData("ALTER TABLE T DROP FOREIGN KEY fk;", SqlKind.DropConstraint)]
    [InlineData("ALTER TABLE T DROP CONSTRAINT c;", SqlKind.DropConstraint)]
    [InlineData("ALTER TABLE T DROP PRIMARY KEY;", SqlKind.DropConstraint)]
    public void Parser_recognizes_constraint_commands(string sql, SqlKind kind) =>
        Assert.Equal(kind, Assert.Single(SqlScriptParser.Parse(sql)).Kind);

    [Fact]
    public void Parser_keeps_primary_key_columns_without_prefix_length_or_order()
    {
        var c = Assert.Single(SqlScriptParser.Parse("ALTER TABLE T ADD PRIMARY KEY (`a`(10) DESC, b);"));
        Assert.Equal(new[] { "a", "b" }, c.KeyColumns);
    }

    // ---------------------------------------------------------------- foreign key
    [Fact]
    public void Example_script_with_the_foreign_key_already_in_the_database_is_Already_applied()
    {
        var sql = "ALTER TABLE ARTGOR ADD ART_FDOAJU VARCHAR(20) DEFAULT NULL;\n" + Fk;
        var check = ScriptChecker.Check(sql, Db());
        Assert.Equal(new[] { CmdState.Exists, CmdState.Exists }, check.Commands.Select(c => c.State));
        Assert.Equal("Já aplicado", check.StatusText);
        Assert.False(check.NeedsRun());
    }

    [Fact]
    public void Foreign_key_that_is_not_in_the_database_is_Missing_and_goes_to_the_file()
    {
        var s = Db();
        s.ForeignKeys.Clear();
        s.Constraints["ARTGOR"].Clear();
        var c = One(Fk, s);
        Assert.Equal(CmdState.Missing, c.State);
        Assert.Contains("FK_ARTGOR_03 não existe", c.Detail);
    }

    [Fact]
    public void Foreign_key_to_a_table_that_does_not_exist_says_so()
    {
        var s = Db();
        s.ForeignKeys.Clear();
        var c = One("ALTER TABLE ARTGOR ADD CONSTRAINT FK_NOVA FOREIGN KEY (ART_FDOAJU) REFERENCES NAOEXISTE(id);", s);
        Assert.Equal(CmdState.Missing, c.State);
        Assert.Contains("NAOEXISTE também não existe", c.Detail);
    }

    [Theory]
    [InlineData("ALTER TABLE ARTGOR ADD CONSTRAINT FK_ARTGOR_03 FOREIGN KEY (OUTRA) REFERENCES FATDOR(AUTOINCREM) ON UPDATE CASCADE ON DELETE SET NULL;", "colunas")]
    [InlineData("ALTER TABLE ARTGOR ADD CONSTRAINT FK_ARTGOR_03 FOREIGN KEY (ART_FDOAJU) REFERENCES OUTRATAB(AUTOINCREM) ON UPDATE CASCADE ON DELETE SET NULL;", "referencia")]
    [InlineData("ALTER TABLE ARTGOR ADD CONSTRAINT FK_ARTGOR_03 FOREIGN KEY (ART_FDOAJU) REFERENCES FATDOR(ID) ON UPDATE CASCADE ON DELETE SET NULL;", "referencia")]
    [InlineData("ALTER TABLE ARTGOR ADD CONSTRAINT FK_ARTGOR_03 FOREIGN KEY (ART_FDOAJU) REFERENCES FATDOR(AUTOINCREM) ON UPDATE CASCADE ON DELETE CASCADE;", "ON DELETE")]
    [InlineData("ALTER TABLE ARTGOR ADD CONSTRAINT FK_ARTGOR_03 FOREIGN KEY (ART_FDOAJU) REFERENCES FATDOR(AUTOINCREM) ON DELETE SET NULL;", "ON UPDATE")]
    public void Foreign_key_with_the_same_name_but_anything_different_Diverges_and_says_what(string sql, string part)
    {
        var c = One(sql);
        Assert.Equal(CmdState.Diverges, c.State);
        Assert.Contains(part, c.Detail);
        Assert.Equal("ALTER TABLE ARTGOR DROP FOREIGN KEY FK_ARTGOR_03;", c.Suggestions[0].Text);   // sugestao: recriar
        Assert.False(ScriptChecker.Check(sql, Db()).NeedsRun());   // divergente nao vai sozinho para o arquivo
    }

    [Fact]
    public void Missing_rules_in_the_script_mean_NO_ACTION_and_RESTRICT_equals_NO_ACTION()
    {
        var s = new DbSchema();
        s.Add("A", "x", "int"); s.Add("B", "id", "int");
        s.AddForeignKeyColumn("A", "fk", "x", "B", "id", "RESTRICT", "NO ACTION");
        Assert.Equal(CmdState.Exists, One("ALTER TABLE A ADD CONSTRAINT fk FOREIGN KEY (x) REFERENCES B(id);", s).State);
        Assert.Equal(CmdState.Exists, One("ALTER TABLE A ADD CONSTRAINT fk FOREIGN KEY (x) REFERENCES B(id) ON DELETE RESTRICT ON UPDATE NO ACTION;", s).State);
    }

    [Fact]
    public void Unnamed_foreign_key_is_found_by_columns_and_target_whatever_the_automatic_name()
    {
        var s = new DbSchema();
        s.Add("A", "x", "int"); s.Add("B", "id", "int");
        s.AddForeignKeyColumn("A", "A_ibfk_1", "x", "B", "id", "NO ACTION", "NO ACTION");
        Assert.Equal(CmdState.Exists, One("ALTER TABLE A ADD FOREIGN KEY (x) REFERENCES B(id);", s).State);
        Assert.Equal(CmdState.Missing, One("ALTER TABLE A ADD FOREIGN KEY (x) REFERENCES B(outra);", s).State);
        Assert.Equal(CmdState.Diverges, One("ALTER TABLE A ADD FOREIGN KEY (x) REFERENCES B(id) ON DELETE CASCADE;", s).State);
    }

    [Fact]
    public void Multi_column_foreign_key_must_match_in_order()
    {
        var s = new DbSchema();
        s.Add("A", "x", "int"); s.Add("A", "y", "int"); s.Add("B", "p", "int"); s.Add("B", "q", "int");
        s.AddForeignKeyColumn("A", "fk", "x", "B", "p", "NO ACTION", "NO ACTION");
        s.AddForeignKeyColumn("A", "fk", "y", "B", "q", "NO ACTION", "NO ACTION");
        Assert.Equal(CmdState.Exists, One("ALTER TABLE A ADD CONSTRAINT fk FOREIGN KEY (x, y) REFERENCES B(p, q);", s).State);
        Assert.Equal(CmdState.Diverges, One("ALTER TABLE A ADD CONSTRAINT fk FOREIGN KEY (y, x) REFERENCES B(q, p);", s).State);
    }

    // ---------------------------------------------------------------- primary key, check, drop
    [Fact]
    public void Primary_key_exists_diverges_or_is_missing()
    {
        Assert.Equal(CmdState.Exists, One("ALTER TABLE T ADD PRIMARY KEY (id);").State);
        var other = One("ALTER TABLE T ADD PRIMARY KEY (id, k);");
        Assert.Equal(CmdState.Diverges, other.State);
        Assert.Equal("ALTER TABLE T DROP PRIMARY KEY;", other.Suggestions[0].Text);
        var s = Db();
        s.Add("SEMPK", "a", "int");
        Assert.Equal(CmdState.Missing, One("ALTER TABLE SEMPK ADD PRIMARY KEY (a);", s).State);
    }

    [Fact]
    public void Check_constraint_is_found_by_name()
    {
        Assert.Equal(CmdState.Exists, One("ALTER TABLE T ADD CONSTRAINT ck_pos CHECK (k > 0);").State);
        Assert.Equal(CmdState.Missing, One("ALTER TABLE T ADD CONSTRAINT ck_outra CHECK (k > 0);").State);
    }

    [Fact]
    public void Drop_constraint_is_done_when_it_no_longer_exists()
    {
        Assert.Equal(CmdState.Missing, One("ALTER TABLE ARTGOR DROP FOREIGN KEY FK_ARTGOR_03;").State);
        Assert.Equal(CmdState.Exists, One("ALTER TABLE ARTGOR DROP FOREIGN KEY FK_JA_REMOVIDA;").State);
        Assert.Equal(CmdState.Missing, One("ALTER TABLE T DROP PRIMARY KEY;").State);
        var s = Db();
        s.Add("SEMPK", "a", "int");
        Assert.Equal(CmdState.Exists, One("ALTER TABLE SEMPK DROP PRIMARY KEY;", s).State);
    }

    // ---------------------------------------------------------------- DROP seguido do ADD do mesmo objeto
    [Fact]
    public void Drop_foreign_key_followed_by_the_add_of_the_same_name_follows_the_add()
    {
        // script ja aplicado: o ADD existe igual. O DROP sozinho "ainda existe" => iria para o arquivo e apagaria a FK certa
        var sql = "ALTER TABLE ARTGOR DROP FOREIGN KEY FK_ARTGOR_03;\n" + Fk;
        var check = ScriptChecker.Check(sql, Db());
        Assert.Equal(new[] { CmdState.Exists, CmdState.Exists }, check.Commands.Select(c => c.State));
        Assert.False(check.NeedsRun());
    }

    [Fact]
    public void Drop_index_and_drop_column_followed_by_their_add_follow_the_add()
    {
        var s = Db();
        s.AddIndex("T", "ix_k");
        var idx = ScriptChecker.Check("DROP INDEX ix_k ON T;\nCREATE INDEX ix_k ON T (k);", s);
        Assert.Equal(new[] { CmdState.Exists, CmdState.Exists }, idx.Commands.Select(c => c.State));
        var col = ScriptChecker.Check("ALTER TABLE T DROP COLUMN k;\nALTER TABLE T ADD COLUMN k INT;", s);
        Assert.Equal(new[] { CmdState.Exists, CmdState.Exists }, col.Commands.Select(c => c.State));
    }

    // ---------------------------------------------------------------- arquivo gerado
    [Fact]
    public void Divergent_foreign_key_goes_to_the_suggestion_section_as_DROP_then_ADD()
    {
        var sql = "ALTER TABLE ARTGOR ADD CONSTRAINT FK_ARTGOR_03 FOREIGN KEY (ART_FDOAJU) REFERENCES FATDOR(AUTOINCREM) ON DELETE CASCADE;";
        var row = new ScriptRow("v1", "SCRIPT_1.sql", sql.Length, @"C:\x\SCRIPT_1.sql", null, false);
        row.Check = ScriptChecker.Check(sql, Db());
        var text = System.Text.Encoding.Latin1.GetString(ScriptScanner.Combine(new[] { row }, new List<string>(), true, null, includeSuggestions: true));
        Assert.True(text.IndexOf("DROP FOREIGN KEY FK_ARTGOR_03;", StringComparison.Ordinal) < text.IndexOf("ADD CONSTRAINT FK_ARTGOR_03", StringComparison.Ordinal));
        Assert.Contains("ON DELETE", text);   // o comentario explica o que diverge
    }
}
