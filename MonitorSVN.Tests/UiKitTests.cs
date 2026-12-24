using System.Windows;
using System.Windows.Controls;
using Xunit;

namespace MonitorSVN.Tests;

public class UiKitTests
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
    public void StyleTool_never_exceeds_the_screen_and_is_independent()
    {
        Sta(() =>
        {
            var w = new Window();
            UiKit.StyleTool(w, "T", 100000, 100000, 100000, 100000);
            Assert.True(w.Width <= SystemParameters.WorkArea.Width);
            Assert.True(w.Height <= SystemParameters.WorkArea.Height);
            Assert.True(w.MinWidth <= w.Width && w.MinHeight <= w.Height);
            Assert.True(w.ShowInTaskbar);
            Assert.Null(w.Owner);
            Assert.Equal("T", w.Title);
            Assert.Equal(UiKit.FontName, w.FontFamily.Source);
        });
    }

    [Fact]
    public void StyleDialog_is_a_fixed_width_dialog_without_taskbar_entry()
    {
        Sta(() =>
        {
            var w = new Window();
            UiKit.StyleDialog(w, null, "D", 560);
            Assert.Equal(560, w.Width);
            Assert.Equal(SizeToContent.Height, w.SizeToContent);
            Assert.Equal(ResizeMode.NoResize, w.ResizeMode);
            Assert.False(w.ShowInTaskbar);
            Assert.Null(w.Owner);
        });
    }

    [Fact]
    public void Footer_puts_status_left_and_button_right_and_close_button_is_standard()
    {
        Sta(() =>
        {
            var w = new Window();
            var close = UiKit.CloseButton(w);
            var status = new TextBlock();
            var f = UiKit.Footer(status, close);
            Assert.Equal(0, Grid.GetColumn(status));
            Assert.Equal(1, Grid.GetColumn(close));
            Assert.True(close.IsCancel);
            Assert.Equal("Fechar", close.Content);
        });
    }
}
