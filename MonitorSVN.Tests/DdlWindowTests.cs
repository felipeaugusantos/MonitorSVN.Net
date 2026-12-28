using System.Windows;
using MonitorSVN.Models;
using Xunit;

namespace MonitorSVN.Tests;

public class DdlWindowTests
{
    [Fact]
    public void Window_builds_shows_and_loads_empty_tracking()
    {
        Exception? error = null;
        var dir = Path.Combine(Path.GetTempPath(), "msvn_ddlw_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var t = new Thread(() =>
        {
            try
            {
                var w = new DdlWindow(null!, new AppSettings(), dir);
                w.Measure(new Size(1020, 800));
                w.Arrange(new Rect(0, 0, 1020, 800));
                w.UpdateLayout();
                Assert.Equal("Conferência de DDL", w.Title);
                w.ShowActivated = false;
                w.Show();
                // deixa o Loaded rodar (le o acompanhamento, que esta vazio)
                var frame = new System.Windows.Threading.DispatcherFrame();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
                System.Windows.Threading.Dispatcher.PushFrame(frame);
                w.Close();
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        try { Directory.Delete(dir, true); } catch (IOException) { }
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }
}
