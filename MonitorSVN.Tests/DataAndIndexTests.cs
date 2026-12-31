using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class DataAndIndexTests
{
    private static DbSchema Schema()
    {
        var s = new DbSchema();
        s.Add("PARAM", "ID", "int(11)");
        s.Add("PARAM", "NOME", "varchar(20)");
        s.Add("PARAM", "ATIVO", "tinyint(1)");
        s.AddPrimaryKeyColumn("PARAM", "ID");
        s.Add("SEMPK", "A", "int(11)");
        s.Add("COMPOSTA", "A", "int(11)");
        s.Add("COMPOSTA", "B", "int(11)");
        s.AddPrimaryKeyColumn("COMPOSTA", "A");
        s.AddPrimaryKeyColumn("COMPOSTA", "B");
        return s;
    }

    /// <summary>Banco falso: guarda os SELECT recebidos e responde pelo conteudo.</summary>
    private sealed class Fake
    {
        public readonly List<string> Sql = new();
        public Func<string, long[]?> Answer = _ => new long[] { 0 };
        public (long[]?, string?) Run(string s) { Sql.Add(s); var a = Answer(s); return a is null ? (null, "erro de teste") : (a, null); }
    }

    private static CheckedCommand One(string sql, Fake db) => ScriptChecker.Check(sql, Schema(), false, db.Run).Commands[0];

    [Fact]
    public void Insert_whose_key_exists_is_already_applied()
    {
        var db = new Fake { Answer = _ => new long[] { 1, 1 } };
        var c = One("INSERT INTO PARAM (ID, NOME) VALUES (1, 'a'), (2, 'b');", db);
        Assert.Equal(CmdState.Exists, c.State);
        Assert.Single(db.Sql);
        Assert.Contains("`ID` = 1", db.Sql[0]);
        Assert.Contains("`ID` = 2", db.Sql[0]);
        Assert.StartsWith("SELECT", db.Sql[0]);
    }

    [Fact]
    public void Insert_without_any_existing_row_is_missing_and_goes_to_the_file()
    {
        var c = One("INSERT INTO PARAM (ID, NOME) VALUES (7, 'x');", new Fake { Answer = _ => new long[] { 0 } });
        Assert.Equal(CmdState.Missing, c.State);
        Assert.True(c.PendingMissing);
    }

    [Fact]
    public void Insert_with_some_rows_present_diverges_for_review()
    {
        var c = One("INSERT INTO PARAM (ID, NOME) VALUES (1, 'a'), (2, 'b'), (3, 'c');", new Fake { Answer = _ => new long[] { 1, 0, 0 } });
        Assert.Equal(CmdState.Diverges, c.State);
        Assert.Contains("1 de 3", c.Detail);
        Assert.False(c.PendingMissing);
    }

    [Fact]
    public void Insert_without_column_list_uses_the_table_column_order_and_composite_keys()
    {
        var db = new Fake { Answer = _ => new long[] { 1 } };
        var c = One("INSERT INTO COMPOSTA VALUES (5, 6);", db);
        Assert.Equal(CmdState.Exists, c.State);
        Assert.Contains("`A` = 5 AND `B` = 6", db.Sql[0]);
    }

    [Theory]
    [InlineData("INSERT INTO SEMPK (A) VALUES (1);")]                                   // sem chave primaria
    [InlineData("INSERT INTO PARAM (NOME) VALUES ('x');")]                              // chave nao informada
    [InlineData("INSERT INTO PARAM (ID, NOME) VALUES (NOW(), 'x');")]                   // chave nao e literal
    [InlineData("INSERT INTO PARAM (ID) SELECT ID FROM OUTRA;")]                        // INSERT ... SELECT
    [InlineData("INSERT INTO PARAM (ID) VALUES (1) ON DUPLICATE KEY UPDATE NOME = 'x';")]
    [InlineData("INSERT INTO NAOEXISTE (ID) VALUES (1);")]
    public void Insert_that_cannot_be_understood_stays_unverifiable_and_never_queries(string sql)
    {
        var db = new Fake();
        Assert.Equal(CmdState.Unverifiable, One(sql, db).State);
        Assert.Empty(db.Sql);
    }

    [Fact]
    public void Query_error_makes_the_command_unverifiable_with_the_reason()
    {
        var c = One("INSERT INTO PARAM (ID) VALUES (1);", new Fake { Answer = _ => null });
        Assert.Equal(CmdState.Unverifiable, c.State);
        Assert.Contains("erro de teste", c.Detail);
    }

    [Fact]
    public void Update_is_applied_when_no_row_differs()
    {
        var db = new Fake { Answer = _ => new long[] { 0 } };
        var c = One("UPDATE PARAM SET ATIVO = 1, NOME = 'x' WHERE ID > 3;", db);
        Assert.Equal(CmdState.Exists, c.State);
        Assert.Contains("COUNT(*)", db.Sql[0]);
        Assert.Contains("(ID > 3) AND NOT (`ATIVO` <=> 1 AND `NOME` <=> 'x')", db.Sql[0]);
        Assert.Equal(CmdState.Missing, One("UPDATE PARAM SET ATIVO = 1;", new Fake { Answer = _ => new long[] { 12 } }).State);
    }

    [Theory]
    [InlineData("UPDATE PARAM SET ID = ID + 1 WHERE ID = 1;")]          // expressao: nao e idempotente
    [InlineData("UPDATE PARAM SET NOME = UPPER(NOME);")]
    [InlineData("UPDATE PARAM SET ATIVO = 1 WHERE ID = 1 LIMIT 1;")]
    [InlineData("UPDATE PARAM P JOIN OUTRA O ON O.ID = P.ID SET P.ATIVO = 1;")]
    public void Update_with_expression_limit_or_join_is_not_checked(string sql)
    {
        var db = new Fake();
        Assert.Equal(CmdState.Unverifiable, One(sql, db).State);
        Assert.Empty(db.Sql);
    }

    [Fact]
    public void Delete_is_applied_when_nothing_is_left_to_delete()
    {
        Assert.Equal(CmdState.Exists, One("DELETE FROM PARAM WHERE ID = 9;", new Fake { Answer = _ => new long[] { 0 } }).State);
        var c = One("DELETE FROM PARAM WHERE ID = 9;", new Fake { Answer = _ => new long[] { 3 } });
        Assert.Equal(CmdState.Missing, c.State);
        Assert.Contains("3 linha(s)", c.Detail);
    }

    [Fact]
    public void Without_a_probe_data_commands_stay_unverifiable()
    {
        Assert.Equal(CmdState.Unverifiable, ScriptChecker.Check("INSERT INTO PARAM (ID) VALUES (1);", Schema()).Commands[0].State);
    }

    [Fact]
    public void Probe_only_receives_select_statements()
    {
        var db = new Fake();
        foreach (var sql in new[] { "INSERT INTO PARAM (ID) VALUES (1);", "UPDATE PARAM SET ATIVO = 1;", "DELETE FROM PARAM;", "DELETE FROM PARAM WHERE ID = 1;" })
            One(sql, db);
        Assert.NotEmpty(db.Sql);
        Assert.All(db.Sql, s => Assert.StartsWith("SELECT", s));
    }

    // ---- avisos de comandos destrutivos ----

    [Theory]
    [InlineData("DROP TABLE X;", "DROP TABLE")]
    [InlineData("ALTER TABLE PARAM DROP COLUMN NOME;", "DROP COLUMN")]
    [InlineData("DELETE FROM PARAM WHERE ID = 1;", "DELETE apaga linhas")]
    [InlineData("DELETE FROM PARAM;", "DELETE sem WHERE")]
    [InlineData("TRUNCATE TABLE PARAM;", "TRUNCATE")]
    [InlineData("UPDATE PARAM SET ATIVO = 0;", "UPDATE sem WHERE")]
    [InlineData("UPDATE PARAM SET NOME = 'WHERE' ;", "UPDATE sem WHERE")]   // WHERE dentro de texto nao conta
    public void Destructive_commands_get_a_warning(string sql, string part)
    {
        var danger = ScriptChecker.Check(sql, Schema()).Commands[0].Danger;
        Assert.NotNull(danger);
        Assert.Contains(part, danger);
    }

    [Theory]
    [InlineData("UPDATE PARAM SET ATIVO = 0 WHERE ID = 1;")]
    [InlineData("INSERT INTO PARAM (ID) VALUES (1);")]
    [InlineData("ALTER TABLE PARAM ADD X INT;")]
    [InlineData("-- DELETE FROM PARAM;\nSELECT 1;")]
    public void Harmless_commands_have_no_warning(string sql) =>
        Assert.Null(ScriptChecker.Check(sql, Schema()).Commands[0].Danger);

    [Fact]
    public void Warning_goes_to_summary_detail_and_a_comment_in_the_sql_file()
    {
        var sql = "DELETE FROM PARAM WHERE ID = 9;";
        var row = new ScriptRow("v", "SCRIPT_1.sql", sql.Length, @"C:\x\SCRIPT_1.sql", null, false);
        row.Check = ScriptChecker.Check(sql, Schema());
        Assert.True(row.HasDanger);
        Assert.Contains("1 destrutivo(s)", row.Summary);
        Assert.Contains("ATENÇÃO: DELETE apaga linhas", ScriptChecker.Describe(row.Check!));
        var file = System.Text.Encoding.Latin1.GetString(ScriptScanner.Combine(new[] { row }, new List<string>()));
        Assert.Contains("-- ATENCAO: DELETE apaga linhas.\r\nDELETE FROM PARAM WHERE ID = 9;", file);
        Assert.Contains("Atenção", ScriptScanner.ToCommandsCsv(new[] { row }));
    }

    [Fact]
    public void Already_applied_destructive_command_does_not_count_as_danger()
    {
        var row = new ScriptRow("v", "S.sql", 5, @"C:\x\S.sql", null, false);
        row.Check = ScriptChecker.Check("DELETE FROM PARAM WHERE ID = 9;", Schema(), false, new Fake { Answer = _ => new long[] { 0 } }.Run);
        Assert.False(row.HasDanger);
    }

    // ---- colunas do indice ----

    private static DbSchema WithIndex(params string[] cols)
    {
        var s = Schema();
        s.AddIndex("PARAM", "IX_NOME");
        foreach (var c in cols) s.AddIndexColumn("PARAM", "IX_NOME", c);
        return s;
    }

    [Theory]
    [InlineData("CREATE INDEX IX_NOME ON PARAM (NOME, ATIVO);")]
    [InlineData("ALTER TABLE PARAM ADD INDEX IX_NOME (NOME ASC, ATIVO);")]
    [InlineData("CREATE INDEX IX_NOME ON PARAM (`nome`(10), `ativo`);")]            // tamanho do prefixo e caixa ignorados
    public void Index_with_the_same_columns_exists(string sql) =>
        Assert.Equal(CmdState.Exists, ScriptChecker.Check(sql, WithIndex("NOME", "ATIVO")).Commands[0].State);

    [Theory]
    [InlineData("CREATE INDEX IX_NOME ON PARAM (NOME);")]
    [InlineData("ALTER TABLE PARAM ADD UNIQUE INDEX IX_NOME (ATIVO, NOME);")]        // ordem diferente
    [InlineData("ALTER TABLE PARAM ADD CONSTRAINT IX_NOME UNIQUE (NOME, ID);")]
    public void Index_with_other_columns_diverges_with_a_recreate_suggestion(string sql)
    {
        var c = ScriptChecker.Check(sql, WithIndex("NOME", "ATIVO")).Commands[0];
        Assert.Equal(CmdState.Diverges, c.State);
        Assert.Equal("Colunas do índice", c.DivergenceKind);
        Assert.Equal(2, c.Suggestions.Count);
        Assert.Contains("DROP INDEX IX_NOME", c.Suggestions[0].Text);
        Assert.Contains("Pede:", ScriptChecker.Describe(new ScriptCheck { Commands = { c } }));
    }

    [Fact]
    public void Index_missing_stays_missing_and_unknown_columns_keep_the_old_name_only_check()
    {
        Assert.Equal(CmdState.Missing, ScriptChecker.Check("CREATE INDEX IX_NOVO ON PARAM (NOME);", WithIndex("NOME")).Commands[0].State);
        var s = Schema();
        s.AddIndex("PARAM", "IX_NOME");   // banco sem colunas do indice: so o nome e conferido
        Assert.Equal(CmdState.Exists, ScriptChecker.Check("CREATE INDEX IX_NOME ON PARAM (NOME);", s).Commands[0].State);
    }

    [Fact]
    public void Parser_reads_the_index_columns()
    {
        var cmds = SqlScriptParser.Parse("CREATE UNIQUE INDEX I1 ON T (a, b(5) DESC);\nALTER TABLE T ADD KEY I2 (c), ADD CONSTRAINT I3 UNIQUE (d, e);");
        Assert.Equal(new[] { "a", "b" }, cmds[0].KeyColumns);
        Assert.Equal(new[] { "c" }, cmds[1].KeyColumns);
        Assert.Equal(new[] { "d", "e" }, cmds[2].KeyColumns);
    }

    [Theory]
    [InlineData("DELETE FROM PARAM WHERE 1=1); SET SESSION TRANSACTION READ WRITE; DROP TABLE VITIMA; SELECT (1")]
    [InlineData("UPDATE PARAM SET ATIVO = 1 WHERE 1=1); SET SESSION TRANSACTION READ WRITE; DROP TABLE VITIMA; SELECT (1")]
    [InlineData("DELETE FROM PARAM WHERE 1) UNION SELECT 'x' INTO OUTFILE '/tmp/x' FROM PARAM WHERE (1")]
    [InlineData("DELETE FROM PARAM WHERE 1) UNION SELECT (1")]
    [InlineData("DELETE FROM PARAM WHERE ID = 1; DROP TABLE VITIMA")]
    [InlineData("DELETE FROM PARAM WHERE NOME = 'sem fim")]
    public void Where_that_escapes_the_condition_is_never_sent_to_the_database(string sql)
    {
        var db = new Fake();
        var c = One($"DELIMITER $$\n{sql}$$\n", db);
        Assert.Equal(CmdState.Unverifiable, c.State);
        Assert.Empty(db.Sql);
    }

    [Fact]
    public void Where_with_semicolon_parenthesis_and_into_inside_quotes_is_still_checked()
    {
        var db = new Fake();
        var c = One("DELETE FROM PARAM WHERE (NOME = 'a;b) into' OR `ID` IN (1, 2)) AND NOME <> \"x;(\";", db);
        Assert.Equal(CmdState.Exists, c.State);
        Assert.Single(db.Sql);
    }

    [Theory]
    [InlineData("SELECT 1; DROP TABLE VITIMA")]
    [InlineData("SELECT 1 INTO OUTFILE '/tmp/x'")]
    [InlineData("DROP TABLE VITIMA")]
    public void Probe_refuses_anything_but_one_plain_select_before_connecting(string sql)
    {
        using var probe = new MySqlProbe("host.invalido", 3306, "u", "p", "d", CancellationToken.None);
        var (values, error) = probe.Query(sql);
        Assert.Null(values);
        Assert.Equal("só uma consulta SELECT simples é permitida", error);
    }
}

/// <summary>A conferencia usa o sql_mode do servidor, entao o guarda precisa valer em qualquer modo de aspas.</summary>
public class SqlGuardModeTests
{
    [Theory]
    [InlineData(@"x = 'a\' ; DROP TABLE t; -- '")]            // NO_BACKSLASH_ESCAPES: o texto fecha no segundo '
    [InlineData(@"x = ""a\"" ; DROP TABLE t; -- """)]         // ANSI_QUOTES: nome entre aspas nao usa "\"
    [InlineData(@"x = 1 /*'*/ ; DROP TABLE t; /*'*/")]        // aspas dentro de comentario nao abrem texto
    [InlineData("x = 1 #'\n; DROP TABLE t; #'")]
    public void Rejects_what_escapes_in_any_mode(string where) =>
        Assert.False(MonitorSVN.Services.SqlGuard.IsContained(where));

    [Theory]
    [InlineData(@"""ID"" = 1")]
    [InlineData(@"Caminho = 'C:\\dados'")]
    [InlineData("Obs = 'it''s ; # -- /* (' AND ID = 1")]
    public void Accepts_simple_conditions(string where) =>
        Assert.True(MonitorSVN.Services.SqlGuard.IsContained(where));
}
