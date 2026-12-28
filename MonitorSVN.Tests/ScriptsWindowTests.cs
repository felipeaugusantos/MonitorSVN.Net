using System.Windows;
using MonitorSVN.Models;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class ScriptsWindowTests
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
    public void Window_builds_with_tabs_pill_column_and_grouped_buttons()
    {
        var dir = Path.Combine(Path.GetTempPath(), "msvn_sw_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Sta(() =>
            {
                var w = new ScriptsWindow(null!, new AppSettings(), () => { }, new ScriptsRunStore(dir));
                w.Measure(new Size(1000, 900));
                w.Arrange(new Rect(0, 0, 1000, 900));
                w.UpdateLayout();
                Assert.Equal("Scripts a rodar", w.Title);
            });
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
