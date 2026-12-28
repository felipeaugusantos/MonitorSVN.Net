using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MonitorSVN;

/// <summary>
/// Pecas comuns das janelas do app (cabecalho, cartao, rotulo de campo, rodape, botao Fechar e a configuracao basica de
/// janela), para todas terem o mesmo espacamento, fonte, tema e teclas. Use isto em vez de repetir o bloco em cada janela.
/// </summary>
public static class UiKit
{
    public const string FontName = "Segoe UI";
    public const double FontSizeBase = 13;

    public const double MinScale = 1.0, MaxScale = 1.5, ScaleStep = 0.1;

    /// <summary>Tamanho da interface (1.0 a 1.5). Vale para todas as janelas abertas e para as que abrirem depois.</summary>
    public static double Scale { get; private set; } = 1.0;

    public static void SetScale(double value)
    {
        Scale = Math.Round(Math.Clamp(value, MinScale, MaxScale), 1);
        if (Application.Current is null) return;
        foreach (Window w in Application.Current.Windows) ApplyScale(w);
    }

    /// <summary>Aplica o tamanho da interface ao conteudo da janela (LayoutTransform: o layout se ajusta, nao fica cortado).</summary>
    public static void ApplyScale(Window w)
    {
        if (w.Content is not FrameworkElement fe) return;
        fe.LayoutTransform = Scale <= 1.0 ? System.Windows.Media.Transform.Identity : new System.Windows.Media.ScaleTransform(Scale, Scale);
    }

    private static void Common(Window w, string title)
    {
        w.Loaded += (_, _) => { A11y.Apply(w); ApplyScale(w); };
        w.Title = title;
        w.FontFamily = new System.Windows.Media.FontFamily(FontName);
        w.FontSize = FontSizeBase;
        w.SetResourceReference(Control.BackgroundProperty, "SurfaceBrush");
        w.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        ThemeManager.Attach(w);
    }

    /// <summary>Janela modal pequena: dono, altura pelo conteudo, sem redimensionar, centrada no dono.</summary>
    public static void StyleDialog(Window w, Window? owner, string title, double width)
    {
        w.Owner = owner;
        w.Width = width;
        w.SizeToContent = SizeToContent.Height;
        w.ResizeMode = ResizeMode.NoResize;
        w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        w.ShowInTaskbar = false;
        Common(w, title);
    }

    /// <summary>
    /// Janela independente (sem dono: a principal continua utilizavel), na barra de tarefas, que nunca passa da tela
    /// e fecha com Esc.
    /// </summary>
    public static void StyleTool(Window w, string title, double width, double height, double minWidth, double minHeight)
    {
        var work = SystemParameters.WorkArea;
        w.Width = Math.Min(width, work.Width - 40);
        w.Height = Math.Min(height, work.Height - 40);
        w.MinWidth = Math.Min(minWidth, w.Width);
        w.MinHeight = Math.Min(minHeight, w.Height);
        w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        w.ShowInTaskbar = true;
        Common(w, title);
        // KeyDown (e nao Preview): quem usa Esc antes (lista aberta, caixa de busca) fica com a tecla
        w.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.Handled) return;
            if (Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true }) return;
            e.Handled = true;
            w.Close();
        };
    }

    /// <summary>Titulo grande com subtitulo em cinza, no topo da janela.</summary>
    public static StackPanel Header(string title, string subtitle)
    {
        var t = new TextBlock { Text = title, FontSize = 22, FontWeight = FontWeights.SemiBold };
        var s = new TextBlock { Text = subtitle, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
        s.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        panel.Children.Add(t);
        panel.Children.Add(s);
        return panel;
    }

    /// <summary>Rotulo de campo ou de secao, em cinza e semibold.</summary>
    public static TextBlock FieldLabel(string text)
    {
        var t = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        return t;
    }

    /// <summary>Superficie com borda e cantos arredondados que agrupa um bloco da janela.</summary>
    public static Border Card(UIElement child, Thickness margin)
    {
        var b = new Border { Padding = new Thickness(16), Margin = margin, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Child = child };
        b.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
        b.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        return b;
    }

    /// <summary>Coloca o elemento numa celula do Grid e o adiciona.</summary>
    public static void Place(Grid g, UIElement e, int col, int row)
    {
        Grid.SetColumn(e, col);
        Grid.SetRow(e, row);
        g.Children.Add(e);
    }

    /// <summary>Botao Fechar padrao (Esc tambem fecha). Em janela independente o IsCancel sozinho nao fecha: o Click fecha.</summary>
    public static Button CloseButton(Window w)
    {
        var b = new Button { Content = "Fechar", Width = 90, Height = 34, IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        b.Click += (_, _) => w.Close();
        return b;
    }

    /// <summary>Rodape: texto de status a esquerda e o botao a direita.</summary>
    public static Grid Footer(TextBlock status, Button close)
    {
        var footer = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        status.Margin = new Thickness(0, 0, 12, 0);
        status.VerticalAlignment = VerticalAlignment.Center;
        status.TextWrapping = TextWrapping.Wrap;
        status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        Grid.SetColumn(close, 1);
        footer.Children.Add(status);
        footer.Children.Add(close);
        return footer;
    }

    /// <summary>Campo de senha com botao de olho para mostrar/ocultar. A senha segue guardada como antes: so muda o que se ve na tela.</summary>
    public static Grid PasswordField(PasswordBox pb, string what)
    {
        pb.Width = double.NaN;
        var plain = new TextBox { Height = 32, VerticalContentAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        var eye = new System.Windows.Controls.Primitives.ToggleButton
        {
            Content = "\uE7B3", FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets"), Width = 32, Height = 32, MinHeight = 0,
            Padding = new Thickness(0), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Mostrar a senha",
        };
        System.Windows.Automation.AutomationProperties.SetName(eye, "Mostrar a senha do " + what);
        System.Windows.Automation.AutomationProperties.SetName(pb, "Senha do " + what);
        System.Windows.Automation.AutomationProperties.SetName(plain, "Senha do " + what + " (visível)");
        void Sync()
        {
            var show = eye.IsChecked == true;
            if (show) plain.Text = pb.Password; else pb.Password = plain.Text;
            plain.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            pb.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            eye.ToolTip = show ? "Ocultar a senha" : "Mostrar a senha";
        }
        eye.Checked += (_, _) => Sync();
        eye.Unchecked += (_, _) => Sync();
        plain.TextChanged += (_, _) => { if (plain.Visibility == Visibility.Visible) pb.Password = plain.Text; };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(eye, 1);
        g.Children.Add(pb);
        g.Children.Add(plain);
        g.Children.Add(eye);
        return g;
    }
}
