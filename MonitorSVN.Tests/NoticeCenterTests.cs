using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class NoticeCenterTests
{
    private static readonly DateTime T0 = new(2026, 12, 24, 10, 0, 0);

    [Fact]
    public void Add_counts_unread_and_dedupes_repeats_within_the_window()
    {
        var c = new NoticeCenter();
        Assert.True(c.Add(NoticeKind.Build, NoticeSeverity.Error, "Erro", "v1", T0));
        Assert.False(c.Add(NoticeKind.Build, NoticeSeverity.Error, "Erro", "v1", T0.AddHours(1)));
        Assert.True(c.Add(NoticeKind.Build, NoticeSeverity.Error, "Erro", "v1", T0.AddHours(7)));
        Assert.Equal(2, c.Unread);
    }

    [Fact]
    public void Mark_read_and_clear_read()
    {
        var c = new NoticeCenter();
        c.Add(NoticeKind.Ddl, NoticeSeverity.Warning, "a", "x", T0);
        c.Add(NoticeKind.Monitor, NoticeSeverity.Error, "b", "y", T0.AddMinutes(1));
        Assert.Equal(NoticeSeverity.Error, c.WorstUnread);
        c.MarkRead(c.Items.First(i => i.Title == "b").Id);
        Assert.Equal(1, c.Unread);
        Assert.Equal(NoticeSeverity.Warning, c.WorstUnread);
        Assert.Equal(1, c.ClearRead());
        Assert.Single(c.Items);
        c.MarkAllRead();
        Assert.Null(c.WorstUnread);
    }

    [Fact]
    public void Items_are_newest_first_and_old_ones_expire_and_cap_applies()
    {
        var c = new NoticeCenter();
        c.Add(NoticeKind.Build, NoticeSeverity.Info, "velho", "1", T0);
        c.Add(NoticeKind.Build, NoticeSeverity.Info, "novo", "2", T0.AddDays(31));
        Assert.Equal(["novo"], c.Items.Select(i => i.Title));   // o de 31 dias atras saiu
        for (var i = 0; i < NoticeCenter.MaxItems + 20; i++) c.Add(NoticeKind.Build, NoticeSeverity.Info, "t" + i, "x", T0.AddDays(31).AddMinutes(i + 1));
        Assert.Equal(NoticeCenter.MaxItems, c.Items.Count);
        Assert.Equal("t" + (NoticeCenter.MaxItems + 19), c.Items[0].Title);
    }

    [Fact]
    public void Persists_to_disk_and_survives_a_corrupt_file()
    {
        var path = Path.Combine(Path.GetTempPath(), "avisos-" + Guid.NewGuid() + ".json");
        try
        {
            var c = new NoticeCenter(path);
            c.Add(NoticeKind.Ddl, NoticeSeverity.Warning, "t", "REQ 474378 saiu", T0);
            c.MarkAllRead();
            var again = new NoticeCenter(path);
            Assert.Single(again.Items);
            Assert.Equal(0, again.Unread);
            File.WriteAllText(path, "{ nao e json");
            Assert.Empty(new NoticeCenter(path).Items);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Reqs_are_extracted_without_repeats()
    {
        var n = new NoticeItem { Text = "REQ 474378 saiu nas versoes X.\nREQ 477851 saiu...\nreq 474378 de novo; Reqs sem script: 12" };
        Assert.Equal([474378, 477851], n.Reqs());
    }
}
