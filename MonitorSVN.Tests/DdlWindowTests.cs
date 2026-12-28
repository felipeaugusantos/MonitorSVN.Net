using System.Windows;
using DdlCore = global::DdlMonitor;
using MonitorSVN.Models;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class DdlWindowTests
{
    private static void Sta(Action a)
    {
        Exception? error = null;
        var t = new Thread(() => { try { a(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    [Fact]
    public void Window_builds_and_measures()
    {
        Sta(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "ddlwin-" + Guid.NewGuid().ToString("N"));
            try
            {
                var w = new DdlWindow(null!, new AppSettings(), dir);
                Assert.Equal("Conferência de DDL", w.Title);
                w.Measure(new Size(1020, 800));
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        });
    }

    [Fact]
    public async Task Ignore_then_undo_restores_the_watch_item_and_removes_the_rule()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ddlign-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new DdlCore.State.JsonStateStore(Path.Combine(DdlWatch.WorkFolder(dir), "state.json"));
            var st = new DdlCore.State.MonitorState();
            st.Watch.Add(new DdlCore.State.WatchItem { Req = 7, Folder = "svn://h/x/379.48.2.30.74.150.100", Revision = 10, Signature = "DB|Table:T=Pending" });
            st.Watch.Add(new DdlCore.State.WatchItem { Req = 8, Folder = "svn://h/x/379.48.2.30.74.150.100", Revision = 11 });
            store.Save(st);

            var removed = await DdlWatch.IgnoreAsync(dir, 7, null, "teste", default);
            Assert.Single(removed);
            var after = store.Load();
            Assert.Single(after.Watch);
            Assert.True(after.IsIgnored(7, "x"));

            await DdlWatch.UnignoreAsync(dir, 7, null, default, removed);
            var back = store.Load();
            Assert.Equal(2, back.Watch.Count);
            Assert.False(back.IsIgnored(7, "x"));
            Assert.True(back.Watch.Single(w => w.Req == 7).HasPending);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
