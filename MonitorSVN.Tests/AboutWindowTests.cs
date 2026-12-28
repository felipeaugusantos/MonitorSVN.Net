using System.Windows;
using Xunit;

namespace MonitorSVN.Tests;

public class AboutWindowTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData(null, @"C:\atualizacao")]
    [InlineData("1.0.99999999.0", @"C:\atualizacao\MonitorSVN.exe")]
    public void Window_builds_and_shows_for_every_update_state(string? version, string? path)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var w = new AboutWindow(null!, Path.GetTempPath(), version, path);
                w.Measure(new Size(640, 900));
                w.Arrange(new Rect(0, 0, 640, 900));
                w.UpdateLayout();
                Assert.Equal("Sobre", w.Title);
                w.ShowActivated = false;
                w.Show();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                w.Close();
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }
}
