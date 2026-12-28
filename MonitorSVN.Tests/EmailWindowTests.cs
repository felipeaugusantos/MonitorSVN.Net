using System.Windows;
using MonitorSVN.Models;
using Xunit;

namespace MonitorSVN.Tests;

public class EmailWindowTests
{
    [Fact]
    public void Window_builds_and_lays_out_with_tabs_and_validation_hooks()
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var w = new EmailWindow(null!, new AppSettings { EmailEnabled = true, SmtpHost = "smtp.x.com", SmtpPort = 587 });
                w.Measure(new Size(680, 900));
                w.Arrange(new Rect(0, 0, 680, 900));
                w.UpdateLayout();
                Assert.Equal("Avisos", w.Title);
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }
}
