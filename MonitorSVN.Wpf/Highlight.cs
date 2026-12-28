using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace MonitorSVN;

/// <summary>Propriedades anexadas que escrevem o texto num TextBlock destacando o trecho procurado (sem diferenciar maiusculas).</summary>
public static class Highlight
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached("Text", typeof(string), typeof(Highlight),
        new PropertyMetadata("", (d, _) => Rebuild(d)));
    public static readonly DependencyProperty TermProperty = DependencyProperty.RegisterAttached("Term", typeof(string), typeof(Highlight),
        new PropertyMetadata("", (d, _) => Rebuild(d)));

    public static string GetText(DependencyObject d) => (string)d.GetValue(TextProperty);
    public static void SetText(DependencyObject d, string v) => d.SetValue(TextProperty, v);
    public static string GetTerm(DependencyObject d) => (string)d.GetValue(TermProperty);
    public static void SetTerm(DependencyObject d, string v) => d.SetValue(TermProperty, v);

    /// <summary>Divide o texto em pedacos (texto, e se e o trecho procurado). Pura, para teste.</summary>
    public static List<(string Text, bool Match)> Split(string? text, string? term)
    {
        var result = new List<(string, bool)>();
        text ??= "";
        var q = term?.Trim() ?? "";
        if (q.Length == 0) { if (text.Length > 0) result.Add((text, false)); return result; }
        var pos = 0;
        while (pos < text.Length)
        {
            var i = text.IndexOf(q, pos, StringComparison.OrdinalIgnoreCase);
            if (i < 0) { result.Add((text[pos..], false)); break; }
            if (i > pos) result.Add((text[pos..i], false));
            result.Add((text.Substring(i, q.Length), true));
            pos = i + q.Length;
        }
        return result;
    }

    private static void Rebuild(DependencyObject d)
    {
        if (d is not TextBlock tb) return;
        tb.Inlines.Clear();
        foreach (var (text, match) in Split(GetText(tb), GetTerm(tb)))
        {
            var run = new Run(text);
            if (match)
            {
                run.FontWeight = FontWeights.Bold;
                run.SetResourceReference(TextElement.BackgroundProperty, "WarningSoftBrush");
            }
            tb.Inlines.Add(run);
        }
    }
}
