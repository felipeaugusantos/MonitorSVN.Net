using System.Windows;
using MonitorSVN.Models;
using Xunit;

namespace MonitorSVN.Tests;

public class ModelosWindowTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(7)]
    public void Window_builds_and_shows_with_any_number_of_models(int models)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var settings = new AppSettings { GenerationRoot = Path.Combine(Path.GetTempPath(), "msvn_no_such_" + Guid.NewGuid().ToString("N")) };
                settings.Rules = Enumerable.Range(0, models)
                    .Select(i => new VersionRule { Pattern = "379.48.2.30." + i, TemplateJob = "_" + i + "_Modelo", FileVersion = "48.2.30." + i }).ToList();
                var w = new ModelosWindow(null!, settings, new List<LogEntry>());
                w.Measure(new Size(640, 640));
                w.Arrange(new Rect(0, 0, 640, 640));
                w.UpdateLayout();
                Assert.Equal("Modelos", w.Title);
                Assert.True(w.ResizeMode == ResizeMode.CanResize);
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
