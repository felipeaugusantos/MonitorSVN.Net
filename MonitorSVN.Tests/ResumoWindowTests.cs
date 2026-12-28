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
                var w = new ResumoWindow(null!, data);
                Assert.True(w.ResizeMode == ResizeMode.CanResize && w.SizeToContent == SizeToContent.Manual);
                Assert.Equal("Resumo", w.Title);
                w.Measure(new Size(940, 780));   // monta os modelos de celula e os cartoes sem erro
            }
        });
    }
}
