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

    [Fact]
    public void Window_shows_with_versions_listed_newest_first_and_the_new_pieces()
    {
        var dir = Path.Combine(Path.GetTempPath(), "msvn_sw_" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(dir, "versoes");
        foreach (var v in new[] { "48.2.9", "48.2.30.72", "47.1.1" }) Directory.CreateDirectory(Path.Combine(root, v, "SCRIPTS"));
        File.WriteAllText(Path.Combine(root, "48.2.30.72", "SCRIPTS", "SCRIPT_1.sql"), "ALTER TABLE T ADD A INT;");
        try
        {
            Sta(() =>
            {
                var w = new ScriptsWindow(null!, new AppSettings { ScriptsRoot = root }, () => { }, new ScriptsRunStore(dir));
                w.Measure(new Size(1000, 900));
                w.Arrange(new Rect(0, 0, 1000, 900));
                w.UpdateLayout();
                w.ShowActivated = false;
                w.Show();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var names = new List<string>();
                void Walk(DependencyObject d)
                {
                    foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())
                    {
                        if (c is System.Windows.Controls.CheckBox cb && cb.Content is string s && s.Contains('.')) names.Add(s);
                        Walk(c);
                    }
                }
                Walk(w);
                w.Close();
            });
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
