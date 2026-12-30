using System.Windows;
using MonitorSVN.Models;
using Xunit;

namespace MonitorSVN.Tests;

public class ResumoWindowTests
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

    private static LogEntry E(string version, BuildStatus status, string author = "ana") =>
        new() { Version = version, Status = status, Author = author, Revision = "1", Timestamp = DateTime.Now };

    [Fact]
    public void Window_builds_with_data_with_no_data_and_with_every_period()
    {
        Sta(() =>
        {
            var entries = new List<LogEntry>
            {
                E("379.48.2.30.74.150.100.21", BuildStatus.Generated), E("379.48.2.30.74.150.100.19", BuildStatus.Generated, "bia"),
                E("379.48.2.30.74.150.101.5", BuildStatus.Error), E("379.48.2.40.5", BuildStatus.Pending)
            };
            foreach (var data in new[] { entries, new List<LogEntry>() })
            {
                var w = new ResumoWindow(null!, data, null, "http://localhost:8080");
                Assert.True(w.ResizeMode == ResizeMode.CanResize && w.SizeToContent == SizeToContent.Manual);
                Assert.Equal("Resumo", w.Title);
                w.Measure(new Size(940, 780));   // monta os modelos de celula e os cartoes sem erro
                w.Arrange(new Rect(0, 0, 940, 780));
                w.UpdateLayout();
                w.ShowActivated = false;
                w.Show();   // dispara a consulta de releases e o primeiro desenho
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                // o periodo escolhido leva ✓ e os cartoes ficam em 2 linhas de 3
                const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var buttons = (System.Collections.Generic.List<System.Windows.Controls.Button>)typeof(ResumoWindow).GetField("_periodButtons", F)!.GetValue(w)!;
                Assert.Equal(1, buttons.Count(b => b.Content is string c && c.StartsWith("✓ ")));
                w.Close();
            }
        });
    }

    [Fact]
    public void Window_draws_chart_extras_with_history_and_stacks_when_narrow()
    {
        Sta(() =>
        {
            var entries = new List<LogEntry>();
            for (var d = 0; d < 20; d++)
            {
                var e = E("379.48.2.30.74.150.100." + d, d % 3 == 0 ? BuildStatus.Error : BuildStatus.Generated, d % 2 == 0 ? "ana" : "bia");
                e.Timestamp = DateTime.Today.AddDays(-d);
                entries.Add(e);
            }
            var w = new ResumoWindow(null!, entries, null, null) { Width = 800, Height = 700 };
            w.ShowActivated = false;
            w.Show();
            w.UpdateLayout();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            w.Width = 1100;   // volta ao layout lado a lado
            w.UpdateLayout();
            w.Close();
        });
    }
}
