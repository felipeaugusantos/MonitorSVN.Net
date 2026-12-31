using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using MonitorSVN.Services;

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

    /// <summary>Escolha ligada (tipo, modelo): fundo suave, borda e ✓, sem o estilo do botao de acao.</summary>
    public static void MarkChoice(Button b, bool on, string baseText)
    {
        if (on)
        {
            b.SetResourceReference(Control.BackgroundProperty, "PrimarySoftBrush");
            b.SetResourceReference(Control.BorderBrushProperty, "PrimaryBrush");
            b.FontWeight = FontWeights.SemiBold;
        }
        else
        {
            b.ClearValue(Control.BackgroundProperty);
            b.ClearValue(Control.BorderBrushProperty);
            b.ClearValue(Control.FontWeightProperty);
        }
        if (b.Content is TextBlock tb) tb.Text = on ? "\u2713 " + baseText : baseText;
    }

    /// <summary>Botao "Marcar ▾" com Todos, Nenhum e a marcacao por onde a lib esta (ou falta).</summary>
    public static Button MarkMenu(string whereHeader, string whereTip, Action all, Action none, Action where)
    {
        var b = new Button { Content = "Marcar ▾", Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0) };
        AutomationProperties.SetName(b, "Marcar modelos");
        b.Click += (_, _) =>
        {
            var m = new ContextMenu { PlacementTarget = b, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            MenuItem Item(string header, Action act, string? tip = null)
            {
                var i = new MenuItem { Header = header, ToolTip = tip };
                i.Click += (_, _) => act();
                return i;
            }
            m.Items.Add(Item("Todos os visíveis (Ctrl+A)", all));
            m.Items.Add(Item("Nenhum", none));
            m.Items.Add(new Separator());
            m.Items.Add(Item(whereHeader, where, whereTip));
            m.IsOpen = true;
        };
        return b;
    }

    public static Border Section(string number, string title, UIElement content)
    {
        var num = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Margin = new Thickness(0, 0, 8, 0) };
        num.SetResourceReference(Border.BackgroundProperty, "PrimaryBrush");
        var n = new TextBlock { Text = number, FontSize = 13, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        n.SetResourceReference(TextBlock.ForegroundProperty, "OnPrimaryBrush");
        num.Child = n;
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        head.Children.Add(num);
        head.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var stack = new StackPanel();
        stack.Children.Add(head);
        stack.Children.Add(content);
        var card = UiKit.Card(stack, new Thickness(0, 0, 0, 12));
        card.Tag = (num, n, number);
        return card;
    }

    /// <summary>Troca o numero da secao por ✓ (concluida) e volta ao numero quando deixa de estar.</summary>
    public static void SetDone(Border section, bool done)
    {
        if (section.Tag is not ValueTuple<Border, TextBlock, string> t) return;
        t.Item2.Text = done ? "✓" : t.Item3;
        t.Item1.SetResourceReference(Border.BackgroundProperty, done ? "SuccessBrush" : "PrimaryBrush");
        AutomationProperties.SetHelpText(section, done ? "Concluída" : "");
    }

    // ---- memoria so da sessao (nada disso vai para as configuracoes)
    public static HashSet<string> LastChosen { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public static readonly List<string> History = new();
    private static Point? s_pos;

    public static void RememberPosition(Window w)
    {
        if (s_pos is { } p && p.X >= SystemParameters.VirtualScreenLeft && p.X < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 120
            && p.Y >= SystemParameters.VirtualScreenTop && p.Y < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 120)
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = p.X;
            w.Top = p.Y;
        }
        w.Closing += (_, _) => { if (w.WindowState == WindowState.Normal) s_pos = new Point(w.Left, w.Top); };
    }

    /// <summary>Chips dos modelos, em grupos recolhiveis quando os nomes tem familias (clicar alterna o modelo).</summary>
    public sealed class ChipView
    {
        public StackPanel Panel { get; } = new();
        public List<(Expander Box, List<string> Items)> Groups { get; } = new();
    }

    public static ChipView BuildChips(List<string> templates, Dictionary<string, Button> chips, HashSet<string> chosen, Action changed)
    {
        var view = new ChipView();
        var groups = LibPlan.GroupTemplates(templates);
        var multi = groups.Count > 1;
        foreach (var (name, items) in groups)
        {
            var wrap = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            foreach (var t in items)
            {
                // TextBlock no lugar de string: o WPF trata o 1o "_" de um texto como tecla de atalho e o esconderia (_74_Modelo)
                var chip = new Button { Content = new TextBlock { Text = t }, Tag = t, Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 8, 6) };
                var model = t;
                chip.Click += (_, _) => { if (!chosen.Add(model)) chosen.Remove(model); changed(); };
                chips[t] = chip;
                wrap.Children.Add(chip);
            }
            if (!multi) { view.Panel.Children.Add(wrap); continue; }
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(new TextBlock { Text = $"{name} · {items.Count}", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
            var on = new Button { Content = "Marcar", Height = 24, MinHeight = 0, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 6, 0), ToolTip = "Marca os modelos deste grupo" };
            var off = new Button { Content = "Limpar", Height = 24, MinHeight = 0, Padding = new Thickness(8, 0, 8, 0), ToolTip = "Desmarca os modelos deste grupo" };
            AutomationProperties.SetName(on, "Marcar o grupo " + name);
            AutomationProperties.SetName(off, "Limpar o grupo " + name);
            var list = items;
            on.Click += (_, _) => { foreach (var t in list.Where(t => chips[t].Visibility == Visibility.Visible)) chosen.Add(t); changed(); };
            off.Click += (_, _) => { foreach (var t in list) chosen.Remove(t); changed(); };
            head.Children.Add(on);
            head.Children.Add(off);
            var exp = new Expander { Header = head, Content = wrap, IsExpanded = true, Margin = new Thickness(0, 2, 0, 0) };
            view.Groups.Add((exp, list));
            view.Panel.Children.Add(exp);
        }
        return view;
    }

    public static void ApplyChipFilter(ChipView view, Dictionary<string, Button> chips, string query)
    {
        var q = query.Trim();
        foreach (var (t, chip) in chips)
            chip.Visibility = q.Length == 0 || t.Contains(q, StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (box, items) in view.Groups)
            box.Visibility = items.Any(t => chips[t].Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;
    }

    public static RichTextBox NewDiffBox()
    {
        var box = new RichTextBox
        {
            IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(8, 6, 8, 6), Visibility = Visibility.Collapsed, FontFamily = new FontFamily("Consolas"), FontSize = 13,
            // altura limitada: a barra horizontal fica sempre a vista
            MaxHeight = 420
        };
        // sem isto a caixa usa o fundo branco do Windows, e no tema escuro o texto claro some
        box.SetResourceReference(Control.BackgroundProperty, "SurfaceBrush");
        box.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        box.SetResourceReference(Control.BorderBrushProperty, "BorderStrongBrush");
        AutomationProperties.SetName(box, "O que muda neste destino");
        return box;
    }

    /// <summary>Mostra a diferenca: linhas novas em verde (+), retiradas em vermelho (−) e "…" onde nada muda.</summary>
    public static void FillDiff(RichTextBox box, PlanDiff d)
    {
        var doc = new FlowDocument { PagePadding = new Thickness(0), FontFamily = new FontFamily("Consolas"), FontSize = 13, PageWidth = 4000 };
        void Line(string text, string prefix, string? fg, string? bg, bool bold = false)
        {
            var p = new Paragraph { Margin = new Thickness(0) };
            var r = new Run(prefix + text);
            if (bold) r.FontWeight = FontWeights.SemiBold;
            r.SetResourceReference(TextElement.ForegroundProperty, fg ?? "TextBrush");
            if (bg is not null) p.SetResourceReference(TextElement.BackgroundProperty, bg);
            p.Inlines.Add(r);
            doc.Blocks.Add(p);
        }
        if (d.Lines.Count == 0) Line("Sem mudança nos arquivos deste destino.", "", "TextMutedBrush", null);
        foreach (var l in d.Lines)
            switch (l.Kind)
            {
                case LibDiffKind.Add: Line(l.Text, "+ ", "SuccessBrush", "SuccessSoftBrush"); break;
                case LibDiffKind.Del: Line(l.Text, "− ", "DangerBrush", "DangerSoftBrush"); break;
                case LibDiffKind.Gap: Line(l.Text, "", "TextMutedBrush", null, l.Text.StartsWith('—')); break;
                default: Line(l.Text, "  ", null, null); break;
            }
        box.Document = doc;
    }

    /// <summary>Expander com as alteracoes feitas nesta sessao (texto simples).</summary>
    public static (Expander Box, Action Refresh) HistoryBox()
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13 };
        Muted(text);
        var exp = new Expander { Header = "Últimas alterações nesta sessão", Content = text, Margin = new Thickness(0, 0, 0, 12), Visibility = Visibility.Collapsed };
        void Refresh()
        {
            exp.Visibility = History.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            exp.Header = $"Últimas alterações nesta sessão ({History.Count})";
            text.Text = string.Join("\n", History.AsEnumerable().Reverse().Take(10));
        }
        Refresh();
        return (exp, Refresh);
    }

    public static StackPanel DescribedOption(string title, string description)
    {
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        var d = new TextBlock { Text = description, FontSize = 13, TextWrapping = TextWrapping.Wrap };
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
        var t = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold };
        t.SetResourceReference(TextBlock.ForegroundProperty, fg);
        b.Child = t;
        return b;
    }
}
