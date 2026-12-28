using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace MonitorSVN;

/// <summary>Pecas visuais comuns das janelas Incluir lib e Remover lib (so aparencia, sem regra de negocio).</summary>
public static class LibDialogKit
{
    public static Border Banner(string bg, string fg, TextBlock text)
    {
        text.SetResourceReference(TextBlock.ForegroundProperty, fg);
        var b = new Border { Child = text, CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 12), Visibility = Visibility.Collapsed };
        b.SetResourceReference(Border.BackgroundProperty, bg);
        AutomationProperties.SetLiveSetting(b, AutomationLiveSetting.Polite);
        return b;
    }

    public static Border Section(string number, string title, UIElement content)
    {
        var num = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 8, 0) };
        num.SetResourceReference(Border.BackgroundProperty, "PrimaryBrush");
        var n = new TextBlock { Text = number, FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        n.SetResourceReference(TextBlock.ForegroundProperty, "OnPrimaryBrush");
        num.Child = n;
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        head.Children.Add(num);
        head.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var stack = new StackPanel();
        stack.Children.Add(head);
        stack.Children.Add(content);
        return UiKit.Card(stack, new Thickness(0, 0, 0, 12));
    }

    public static StackPanel DescribedOption(string title, string description)
    {
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        var d = new TextBlock { Text = description, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        Muted(d);
        p.Children.Add(d);
        return p;
    }

    public static void Muted(TextBlock t) => t.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
    public static void Danger(TextBlock t) => t.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");

    public static Border Pill(string text, string bg, string fg)
    {
        var b = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 1, 10, 1), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        b.SetResourceReference(Border.BackgroundProperty, bg);
        var t = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold };
        t.SetResourceReference(TextBlock.ForegroundProperty, fg);
        b.Child = t;
        return b;
    }
}
