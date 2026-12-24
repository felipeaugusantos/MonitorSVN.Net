using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using MonitorSVN.Services;
using static MonitorSVN.UiKit;

namespace MonitorSVN;

/// <summary>Sobre: identidade do app (versao, compilacao, executavel), pastas de dados e logs e se ha versao nova.</summary>
public sealed class AboutWindow : Window
{
    private readonly TextBlock _hash = new() { Text = "calculando…", TextWrapping = TextWrapping.Wrap, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12 };
    private readonly TextBlock _status = new();
    private readonly string _dataFolder;
    private readonly string? _newVersion;
    private readonly string? _newPath;
    private readonly CancellationTokenSource _cts = new();

    public AboutWindow(Window owner, string dataFolder, string? newVersion, string? newPath)
    {
        _dataFolder = dataFolder;
        _newVersion = newVersion;
        _newPath = newPath;
        StyleDialog(this, owner, "Sobre", 620);

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var icon = TryIcon();
        if (icon is not null)
        {
            var img = new Image { Source = icon, Width = 56, Height = 56, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(img, Dock.Left);
            head.Children.Add(img);
        }
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = AppInfo.Name, FontSize = 24, FontWeight = FontWeights.SemiBold });
        var ver = new TextBlock { Text = "Versão " + AppInfo.Version };
        ver.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        titles.Children.Add(ver);
        head.Children.Add(titles);

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var row = 0;
        void Add(string label, UIElement value, Button? action = null)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = FieldLabel(label);
            l.Margin = new Thickness(0, 6, 8, 6);
            Place(grid, l, 0, row);
            if (value is FrameworkElement fe) fe.Margin = new Thickness(0, 6, 0, 6);
            Place(grid, value, 1, row);
            if (action is not null) { action.Margin = new Thickness(8, 2, 0, 2); Place(grid, action, 2, row); }
            row++;
        }
        TextBlock Txt(string t) => new() { Text = t, TextWrapping = TextWrapping.Wrap };

        Add("Desenvolvedor", Txt(AppInfo.Developer));
        Add("Compilado em", Txt(AppInfo.BuiltAt is { } b ? b.ToString("dd/MM/yyyy HH:mm") : "—"));
        Add("Máquina", Txt(Environment.MachineName));
        Add("Executável", Txt(AppInfo.ExePath));
        Add("SHA-256", _hash);
        Add("Pasta de dados", Txt(_dataFolder), OpenButton(_dataFolder));
        Add("Pasta de logs", Txt(AppLog.Folder), OpenButton(AppLog.Folder));
        var update = Txt(newVersion is null ? "Nenhuma versão mais nova encontrada" + (string.IsNullOrWhiteSpace(newPath) ? " (configure a pasta de atualização na aba Configurações para ser avisado)." : ".")
            : $"Há a versão v{newVersion} em {newPath}. Feche o app e copie o arquivo novo.");
        if (newVersion is not null) update.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
        Add("Atualização", update, newVersion is not null && _newPath is not null ? OpenButton(System.IO.Path.GetDirectoryName(_newPath)!, "Abrir pasta") : null);

        var keys = new Grid();
        keys.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        keys.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var kr = 0;
        foreach (var (gesture, what) in Shortcuts.Help)
        {
            keys.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Place(keys, new TextBlock { Text = gesture, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 8, 2) }, 0, kr);
            Place(keys, new TextBlock { Text = what, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) }, 1, kr);
            kr++;
        }
        var keysBox = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        keysBox.Children.Add(FieldLabel("Atalhos de teclado"));
        keysBox.Children.Add(keys);

        var copy = new Button { Content = "Copiar informações", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0),
                                ToolTip = "Copia versão, máquina, executável e SHA-256 para mandar ao suporte" };
        copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText($"{AppInfo.Name} v{AppInfo.Version}{Environment.NewLine}Compilado em: {AppInfo.BuiltAt:dd/MM/yyyy HH:mm}{Environment.NewLine}" +
                                  $"Máquina: {Environment.MachineName}{Environment.NewLine}Executável: {AppInfo.ExePath}{Environment.NewLine}SHA-256: {_hash.Text}{Environment.NewLine}" +
                                  $"Dados: {_dataFolder}{Environment.NewLine}Logs: {AppLog.Folder}");
                _status.Text = "Informações copiadas.";
            }
            catch (System.Runtime.InteropServices.COMException) { _status.Text = "Não foi possível acessar a área de transferência."; }
        };
        var close = CloseButton(this);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(copy);
        buttons.Children.Add(close);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

        var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        panel.Children.Add(head);
        panel.Children.Add(Card(grid, new Thickness(0)));
        panel.Children.Add(Card(keysBox, new Thickness(0, 12, 0, 0)));
        panel.Children.Add(_status);
        panel.Children.Add(buttons);
        Content = panel;

        Loaded += async (_, _) => await ShowHashAsync();
        Closed += (_, _) => _cts.Cancel();
    }

    private static BitmapSource? TryIcon()
    {
        try
        {
            using var ico = System.Drawing.Icon.ExtractAssociatedIcon(AppInfo.ExePath);
            return ico is null ? null : Imaging.CreateBitmapSourceFromHIcon(ico.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        }
        catch (Exception ex) when (ex is ArgumentException or IOException) { return null; }
    }

    private Button OpenButton(string folder, string text = "Abrir")
    {
        var b = new Button { Content = text, Height = 28, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0) };
        b.Click += (_, _) =>
        {
            try
            {
                if (!Directory.Exists(folder)) { _status.Text = "A pasta ainda não existe: " + folder; return; }
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                _status.Text = "Não foi possível abrir a pasta: " + ex.Message;
            }
        };
        return b;
    }

    private async Task ShowHashAsync()
    {
        try { _hash.Text = File.Exists(AppInfo.ExePath) ? await AppInfo.Sha256Async(AppInfo.ExePath, _cts.Token) : "—"; }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _hash.Text = "não foi possível ler o executável"; }
    }
}
