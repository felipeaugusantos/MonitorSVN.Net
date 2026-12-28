using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class DdlViewTests
{
    [Theory]
    [InlineData("12345", 12345)]
    [InlineData("  12345 ", 12345)]
    [InlineData("Req 12345", 12345)]
    [InlineData("Req.: 12345", 12345)]
    [InlineData("req. 12345", 12345)]
    [InlineData("#12345", 12345)]
    [InlineData("Requisito 987", 987)]
    public void Req_text_is_cleaned_to_the_number(string text, int expected)
    {
        Assert.True(DdlView.TryParseReq(text, out var req));
        Assert.Equal(expected, req);
        Assert.Null(DdlView.ReqError(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("12 e 34")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("12.5")]
    [InlineData("1234567890123")]
    public void Bad_req_text_is_refused(string text)
    {
        Assert.False(DdlView.TryParseReq(text, out _));
    }

    [Fact]
    public void Req_error_is_only_for_non_empty_invalid_text()
    {
        Assert.Null(DdlView.ReqError(""));
        Assert.Null(DdlView.ReqError("   "));
        Assert.NotNull(DdlView.ReqError("abc"));
    }

    [Fact]
    public void Commands_are_counted_outside_comments()
    {
        var sql = "-- cabecalho;\nALTER TABLE a ADD COLUMN b INT;\n\n# nota;\nCREATE INDEX i ON a(b);\nSELECT 1";
        Assert.Equal(2, DdlView.CountCommands(sql));
        Assert.Equal(0, DdlView.CountCommands(""));
    }

    [Fact]
    public void Inspect_lists_only_recent_sql_files_with_size_and_commands()
    {
        var dir = Path.Combine(Path.GetTempPath(), "msvn_ddlview_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var recent = Path.Combine(dir, "db_a.sql");
            File.WriteAllText(recent, "ALTER TABLE a ADD COLUMN b INT;\nCREATE INDEX i ON a(b);\n");
            var old = Path.Combine(dir, "antigo.sql");
            File.WriteAllText(old, "SELECT 1;\n");
            File.SetLastWriteTime(old, DateTime.Now.AddDays(-3));
            File.WriteAllText(Path.Combine(dir, "nota.txt"), "x;");

            var files = DdlView.Inspect(dir, DateTime.Now.AddMinutes(-1));
            var f = Assert.Single(files);
            Assert.Equal("db_a.sql", f.Name);
            Assert.Equal(2, f.Commands);
            Assert.True(f.Bytes > 0);
            Assert.EndsWith("B", f.SizeText);
            Assert.Empty(DdlView.Inspect(Path.Combine(dir, "nao_existe"), DateTime.Now));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Count_text_changes_when_filtered()
    {
        Assert.Equal("5 requisito(s)", DdlView.CountText(5, 5, false));
        Assert.Equal("2 de 5", DdlView.CountText(2, 5, true));
    }

    [Fact]
    public void Preview_returns_small_files_whole_and_cuts_big_ones_at_a_line()
    {
        var path = Path.Combine(Path.GetTempPath(), "preview-" + Guid.NewGuid().ToString("N") + ".sql");
        try
        {
            File.WriteAllText(path, "ALTER TABLE a ADD x INT;\nALTER TABLE b ADD y INT;\n");
            Assert.Equal(("ALTER TABLE a ADD x INT;\nALTER TABLE b ADD y INT;\n", false), DdlView.ReadPreview(path));
            var (text, truncated) = DdlView.ReadPreview(path, maxChars: 30);
            Assert.True(truncated);
            Assert.Equal("ALTER TABLE a ADD x INT;", text);
        }
        finally { File.Delete(path); }
    }
}
