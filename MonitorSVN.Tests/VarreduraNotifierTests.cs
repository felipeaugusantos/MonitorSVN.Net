using System.Text.Json;
using MonitorSVN.Models;
using MonitorSVN.Services;

namespace MonitorSVN.Tests;

public class VarreduraNotifierTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "msvn-notif-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private AppSettings Settings() => new() { GenerationRoot = _root };

    private static LogEntry Entry(BuildStatus status, string? error = null) => new()
    {
        Revision = "104233",
        Author = "felipe",
        Version = "379.48.2.30.74.150",
        Timestamp = new DateTime(2026, 11, 19, 14, 32, 0),
        Status = status,
        ErrorDetail = error
    };

    private string[] Lines() => File.ReadAllLines(Path.Combine(_root, VarreduraNotifier.FileName));

    [Fact]
    public void Generated_writes_one_json_line_with_version_and_origin()
    {
        VarreduraNotifier.Notify(Settings(), Entry(BuildStatus.Generated));

        var line = Assert.Single(Lines());
        using var doc = JsonDocument.Parse(line);
        var r = doc.RootElement;
        Assert.Equal("379.48.2.30.74.150", r.GetProperty("versao").GetString());
        Assert.Equal("104233", r.GetProperty("revisao").GetString());
        Assert.Equal("felipe", r.GetProperty("autor").GetString());
        Assert.Equal("gerado", r.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, r.GetProperty("detalhe").ValueKind);
    }

    [Fact]
    public void Error_includes_detail_and_events_are_appended()
    {
        VarreduraNotifier.Notify(Settings(), Entry(BuildStatus.Generated));
        VarreduraNotifier.Notify(Settings(), Entry(BuildStatus.Error, "Fatal: acentuação ok"));

        var lines = Lines();
        Assert.Equal(2, lines.Length);
        using var doc = JsonDocument.Parse(lines[1]);
        Assert.Equal("erro", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal("Fatal: acentuação ok", doc.RootElement.GetProperty("detalhe").GetString());
    }

    [Theory]
    [InlineData(BuildStatus.Pending)]
    [InlineData(BuildStatus.InProgress)]
    [InlineData(BuildStatus.Ignored)]
    public void Other_statuses_write_nothing(BuildStatus status)
    {
        VarreduraNotifier.Notify(Settings(), Entry(status));

        Assert.False(File.Exists(Path.Combine(_root, VarreduraNotifier.FileName)));
    }

    [Fact]
    public void Unwritable_root_does_not_throw()
    {
        // um arquivo no lugar da pasta raiz faz CreateDirectory/abertura falhar
        Directory.CreateDirectory(_root);
        var blocker = Path.Combine(_root, "arquivo");
        File.WriteAllText(blocker, "x");

        var ex = Record.Exception(() => VarreduraNotifier.Notify(new AppSettings { GenerationRoot = blocker }, Entry(BuildStatus.Generated)));

        Assert.Null(ex);
    }

    [Fact]
    public void Events_say_where_the_result_came_from()
    {
        VarreduraNotifier.Notify(Settings(), Entry(BuildStatus.Error, "Fatal: x"));
        VarreduraNotifier.Notify(Settings(), Entry(BuildStatus.Error, "Jenkins: build #3 terminou como FAILURE"), VarreduraNotifier.FromJenkins);

        var lines = Lines();
        Assert.Equal("arquivo", JsonDocument.Parse(lines[0]).RootElement.GetProperty("origem").GetString());
        Assert.Equal("jenkins", JsonDocument.Parse(lines[1]).RootElement.GetProperty("origem").GetString());
    }

    [Fact]
    public void An_event_that_could_not_be_written_is_kept_and_written_on_the_next_flush()
    {
        // um arquivo no lugar da pasta raiz impede a gravacao
        Directory.CreateDirectory(_root);
        var blocked = Path.Combine(_root, "rede");
        File.WriteAllText(blocked, "x");
        var settings = new AppSettings { GenerationRoot = blocked };

        VarreduraNotifier.Notify(settings, Entry(BuildStatus.Generated));
        Assert.Equal(1, VarreduraNotifier.PendingCount(settings));

        File.Delete(blocked);                       // a pasta "volta"
        VarreduraNotifier.Flush(settings);

        Assert.Equal(0, VarreduraNotifier.PendingCount(settings));
        var line = Assert.Single(File.ReadAllLines(Path.Combine(blocked, VarreduraNotifier.FileName)));
        Assert.Contains("gerado", line);
    }

    [Fact]
    public void Pending_events_are_written_before_the_new_one_and_keep_their_order()
    {
        Directory.CreateDirectory(_root);
        var blocked = Path.Combine(_root, "rede");
        File.WriteAllText(blocked, "x");
        var settings = new AppSettings { GenerationRoot = blocked };
        var first = Entry(BuildStatus.Generated); first.Revision = "1";
        var second = Entry(BuildStatus.Generated); second.Revision = "2";

        VarreduraNotifier.Notify(settings, first);
        File.Delete(blocked);
        VarreduraNotifier.Notify(settings, second);

        var revisions = File.ReadAllLines(Path.Combine(blocked, VarreduraNotifier.FileName))
            .Select(l => JsonDocument.Parse(l).RootElement.GetProperty("revisao").GetString()).ToArray();
        Assert.Equal(new[] { "1", "2" }, revisions);
    }

    [Fact]
    public void Trim_removes_only_events_older_than_the_limit()
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, VarreduraNotifier.FileName);
        var now = new DateTime(2026, 12, 14, 10, 0, 0);
        File.WriteAllLines(path, new[]
        {
            "{\"quando\":\"2026-08-01T10:00:00\",\"versao\":\"velho\"}",
            "{\"quando\":\"2026-12-01T10:00:00\",\"versao\":\"novo\"}",
            "linha que nao e json",
            "{\"versao\":\"sem data\"}"
        });

        var removed = VarreduraNotifier.Trim(Settings(), now);

        Assert.Equal(1, removed);
        var left = File.ReadAllLines(path);
        Assert.Equal(3, left.Length);
        Assert.DoesNotContain(left, l => l.Contains("velho"));
        Assert.Contains("linha que nao e json", left);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void Trim_does_nothing_when_there_is_no_file_or_nothing_is_old()
    {
        Assert.Equal(0, VarreduraNotifier.Trim(Settings()));
        VarreduraNotifier.Notify(Settings(), Entry(BuildStatus.Generated));
        Assert.Equal(0, VarreduraNotifier.Trim(Settings()));
        Assert.Single(Lines());
    }
}
