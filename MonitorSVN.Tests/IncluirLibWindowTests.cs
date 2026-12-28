using System.Windows;
using MonitorSVN.Models;
using Xunit;

namespace MonitorSVN.Tests;

public class IncluirLibWindowTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(12)]
    public void Window_builds_and_shows_with_any_number_of_models(int models)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var settings = new AppSettings { GenerationRoot = Path.Combine(Path.GetTempPath(), "msvn_no_such_" + Guid.NewGuid().ToString("N")) };
                var names = Enumerable.Range(0, models).Select(i => "_" + i + "_Modelo").ToList();
                var w = new IncluirLibWindow(null!, settings, names, names.FirstOrDefault(), new List<LogEntry>());
                w.Measure(new Size(700, 900));
                w.Arrange(new Rect(0, 0, 700, 900));
                w.UpdateLayout();
                Assert.Equal("Incluir lib nos modelos", w.Title);
                Assert.False(w.Applied);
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

public class RemoverLibWindowTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(12)]
    public void Window_builds_and_shows_with_any_number_of_models(int models)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var settings = new AppSettings { GenerationRoot = Path.Combine(Path.GetTempPath(), "msvn_no_such_" + Guid.NewGuid().ToString("N")) };
                var names = Enumerable.Range(0, models).Select(i => "_" + i + "_Modelo").ToList();
                var w = new RemoverLibWindow(null!, settings, "libTeste", names, names.FirstOrDefault(), new List<LogEntry>());
                w.Measure(new Size(700, 900));
                w.Arrange(new Rect(0, 0, 700, 900));
                w.UpdateLayout();
                Assert.Equal("Remover lib dos modelos", w.Title);
                Assert.False(w.Applied);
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
