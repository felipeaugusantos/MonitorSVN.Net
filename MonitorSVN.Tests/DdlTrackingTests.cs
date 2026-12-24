using DdlCore = global::DdlMonitor;
using MonitorSVN.Models;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class DdlTrackingTests
{
    [Fact]
    public void Tracking_text_lists_pending_and_applied()
    {
        var pending = new DdlCore.State.WatchItem
        {
            Req = 474007, Folder = "svn://h/x/379.48.2.30.74.150.100", Revision = 514166, Author = "joao.campos",
            Date = new DateTimeOffset(2026, 12, 24, 11, 28, 0, TimeSpan.Zero),
            Signature = "BANCO_X|Column:SUBREL.REL_NOVTEL=Pending"
        };
        var applied = new DdlCore.State.AppliedItem
        {
            Req = 1, Folder = "379.48.2.30.74.111.196", Database = "BANCO_Y", Objects = ["T.C"], AppliedAt = new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero)
        };
        var text = DdlWatch.FormatTracking(new DdlWatch.Tracking([pending], [applied]));
        Assert.Contains("AINDA NAO APLICADOS (1)", text);
        Assert.Contains("Req 474007 | 379.48.2.30.74.150.100 | BANCO_X | SUBREL.REL_NOVTEL", text);
        Assert.Contains("JA APLICADOS", text);
        Assert.Contains("Req 1 | 379.48.2.30.74.111.196 | BANCO_Y | T.C", text);
    }

    [Fact]
    public void Empty_tracking_explains_itself()
    {
        var text = DdlWatch.FormatTracking(new DdlWatch.Tracking([], []));
        Assert.Contains("Nenhum script pendente", text);
        Assert.Contains("Nenhum ainda", text);
    }

    [Fact]
    public void Entry_flag_follows_the_tip()
    {
        var e = new LogEntry();
        Assert.False(e.HasPendingDdl);
        e.PendingDdlTip = "x";
        Assert.True(e.HasPendingDdl);
    }
}
