using System.Windows;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class CopyWindowTests
{
    [Fact]
    public void ShortPath_keeps_short_paths_and_trims_long_ones_to_the_last_two_folders()
    {
        Assert.Equal(@"C:\a\b", CopyWindow.ShortPath(@"C:\a\b"));
        var longPath = @"C:\Users\Enzo\Projetos\Muito\Longo\Caminho\De\Rede\Aqui\clientes\379.48.2.30";
        Assert.Equal(@"…\clientes\379.48.2.30", CopyWindow.ShortPath(longPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Window_builds_and_fails_cleanly_when_no_destination_exists(bool cloud)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var project = Path.Combine(Path.GetTempPath(), "msvn_proj_" + Guid.NewGuid().ToString("N"), "379.48.2.30");
                var missingRoot = Path.Combine(Path.GetTempPath(), "msvn_no_such_" + Guid.NewGuid().ToString("N"));
                var w = new CopyWindow(null!, project, cloud, new[] { missingRoot });
                w.Measure(new Size(780, 900));
                w.Arrange(new Rect(0, 0, 780, 900));
                w.UpdateLayout();
                Assert.Contains("379.48.2.30", w.Title);
                w.ShowActivated = false;
                w.Show();
                // Loaded dispara a busca: sem destino existente ela termina sozinha em "Resultado"
                for (var i = 0; i < 5; i++)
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
