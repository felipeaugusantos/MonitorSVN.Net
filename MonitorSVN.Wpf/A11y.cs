using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace MonitorSVN;

/// <summary>
/// Acessibilidade: da nome (AutomationProperties.Name) a quem nao tem, para leitor de tela. Botao so de icone usa o proprio
/// tooltip; campo usa o rotulo que vem antes dele. Nao muda nada visualmente e nao sobrescreve nome ja definido.
/// </summary>
public static class A11y
{
    public static void Apply(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            Apply(child);
        if (root is not FrameworkElement fe || !string.IsNullOrWhiteSpace(AutomationProperties.GetName(fe))) return;

        var name = fe switch
        {
            Button b when IsGlyph(b.Content) => TipText(b),
            TextBox or PasswordBox or ComboBox or ListBox or DatePicker or CheckBox when fe is not CheckBox { Content: string } => LabelFor(fe) ?? TipText(fe),
            DataGrid g => TipText(g),
            _ => null
        };
        if (!string.IsNullOrWhiteSpace(name)) AutomationProperties.SetName(fe, name);
    }

    /// <summary>Icones do Segoe MDL2 ficam na area privada (U+E000..U+F8FF): botao de um caractere assim nao tem texto legivel.</summary>
    public static bool IsGlyph(object? content) => content is string { Length: 1 } s && s[0] is >= '\uE000' and <= '\uF8FF';

    private static string? TipText(FrameworkElement fe) => fe.ToolTip is string s && s.Trim().Length > 0 ? s.Split('\n', '\r')[0].Trim() : null;

    /// <summary>Rotulo do campo: o TextBlock logo antes dele no mesmo painel (ou, em Grid, na mesma coluna, na linha de cima).</summary>
    public static string? LabelFor(FrameworkElement field)
    {
        switch (LogicalTreeHelper.GetParent(field))
        {
            case Grid grid:
            {
                var col = Grid.GetColumn(field);
                var row = Grid.GetRow(field);
                var label = grid.Children.OfType<TextBlock>().FirstOrDefault(t => Grid.GetColumn(t) == col && Grid.GetRow(t) == row - 1);
                return Clean(label?.Text);
            }
            case Panel panel:
            {
                var i = panel.Children.IndexOf(field);
                for (var k = i - 1; k >= 0; k--)
                    if (panel.Children[k] is TextBlock t && Clean(t.Text) is { } text) return text;
                    else if (panel.Children[k] is not TextBlock) break;
                return null;
            }
            default: return null;
        }
    }

    private static string? Clean(string? t) => string.IsNullOrWhiteSpace(t) ? null : t.Trim().TrimEnd(':');
}
