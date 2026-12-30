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

    [Fact]
    public void Window_reads_real_folders_compares_models_and_filters()
    {
        var root = Path.Combine(Path.GetTempPath(), "msvn_modelos_" + Guid.NewGuid().ToString("N"));
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                foreach (var (model, libs) in new[] { ("_A_Modelo", new[] { "libA", "libB" }), ("_B_Modelo", new[] { "libB", "libC" }) })
                {
                    Directory.CreateDirectory(Path.Combine(root, model));
                    File.WriteAllText(Path.Combine(root, model, "_FechamentoArquivos.bat"),
                        string.Join("\r\n", libs.Select(l => @"call comandosCMD\" + l + ".cmd")));
                }
                var settings = new AppSettings { GenerationRoot = root };
                settings.Rules = new List<VersionRule>
                {
                    new() { Pattern = "1.1", TemplateJob = "_A_Modelo", FileVersion = "1" },
                    new() { Pattern = "2.2", TemplateJob = "_B_Modelo", FileVersion = "2" },
                };
                var w = new ModelosWindow(null!, settings, new List<LogEntry>());
                w.ShowActivated = false;
                w.Show();
                var d = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                for (var i = 0; i < 20; i++) { Thread.Sleep(50); d.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle); }
                w.UpdateLayout();
                var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var chips = (Dictionary<string, System.Windows.Controls.Button>)typeof(ModelosWindow).GetField("_chipByModel", flags)!.GetValue(w)!;
                Assert.Single(chips.Values, c => c.Content?.ToString()!.StartsWith("✓ ") == true);   // so o modelo escolhido tem o check
                var row = (System.Windows.Controls.StackPanel)typeof(ModelosWindow).GetField("_compareRow", flags)!.GetValue(w)!;
                Assert.Equal(Visibility.Collapsed, row.Visibility);                                  // comparacao recolhida ate pedir
                var toggle = (System.Windows.Controls.Button)typeof(ModelosWindow).GetField("_compareToggle", flags)!.GetValue(w)!;
                toggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(Visibility.Visible, row.Visibility);
                w.Close();
            }
            catch (Exception ex) { error = ex; }
            finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }
}
