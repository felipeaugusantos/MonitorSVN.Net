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

    [Fact]
    public void Diagnostics_and_every_tab_build_with_real_settings()
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var settings = new MonitorSVN.Models.AppSettings { SvnExecutable = @"C:\nao-existe\svn.exe", UpdateFolder = @"C:\nao-existe-atualizacao" };
                var w = new AboutWindow(null!, Path.GetTempPath(), "1.0.99999999.0", Path.Combine(Path.GetTempPath(), "MonitorSVN.exe"), settings, "Monitorando");
                w.ShowActivated = false;
                w.Show();
                var until = DateTime.Now.AddSeconds(4);
                while (DateTime.Now < until)
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var tabs = (System.Windows.Controls.TabControl)FindTabs(w.Content);
                Assert.Equal(4, tabs.Items.Count);
                for (var i = 0; i < tabs.Items.Count; i++) { tabs.SelectedIndex = i; w.UpdateLayout(); }
                w.Close();
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    private static object FindTabs(object? root)
    {
        if (root is System.Windows.Controls.TabControl tc) return tc;
        if (root is System.Windows.Controls.ContentControl cc && cc.Content is { } c) return FindTabs(c);
        if (root is System.Windows.Controls.Panel p)
            foreach (var child in p.Children) { try { return FindTabs(child); } catch (InvalidOperationException) { } }
        throw new InvalidOperationException("sem abas");
    }
}
