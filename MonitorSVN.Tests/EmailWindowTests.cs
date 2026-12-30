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
                var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var chatOff = (System.Windows.Controls.TextBlock)typeof(EmailWindow).GetField("_chatOff", flags)!.GetValue(w)!;
                var mailOff = (System.Windows.Controls.TextBlock)typeof(EmailWindow).GetField("_mailOff", flags)!.GetValue(w)!;
                Assert.Equal(Visibility.Visible, chatOff.Visibility);      // Chat desligado: avisa que nada e enviado
                Assert.Equal(Visibility.Collapsed, mailOff.Visibility);    // e-mail ligado
                ((System.Windows.Controls.TextBox)typeof(EmailWindow).GetField("_host", flags)!.GetValue(w)!).Text = "outro.servidor.com";
                Assert.Contains("alterado", w.Title);
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }
}
