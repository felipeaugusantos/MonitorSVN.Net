using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MonitorSVN.Services;
using static MonitorSVN.UiKit;

namespace MonitorSVN;

/// <summary>Sobre: identidade do app (versao, compilacao, executavel), pastas de dados e logs, se ha versao nova e os atalhos.</summary>
public sealed class AboutWindow : Window
{
    private readonly TextBlock _hash = new() { Text = "calculando…", TextWrapping = TextWrapping.Wrap, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly ProgressBar _hashProgress = new() { Height = 3, IsIndeterminate = true, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button _hashCopy = new() { Content = "Copiar", Height = 26, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), IsEnabled = false };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button _copyAll = new() { Content = "Copiar informações", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0),
        ToolTip = "Copia versão, máquina, executável e SHA-256 para mandar ao suporte (Ctrl+C)" };
    private readonly DispatcherTimer _copiedTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly string _dataFolder;
    private readonly string? _newVersion;
    private readonly string? _newPath;
    private readonly CancellationTokenSource _cts = new();

    public AboutWindow(Window owner, string dataFolder, string? newVersion, string? newPath)
    {
        _dataFolder = dataFolder;
        _newVersion = newVersion;
        _newPath = newPath;
        StyleDialog(this, owner, "Sobre", 640);
        // nunca passa da tela (notebook de 768 px): o conteudo rola e os botoes ficam sempre visiveis
        MaxHeight = SystemParameters.WorkArea.Height - 40;

        // ---- cabecalho: icone, nome, versao em etiqueta e data da compilacao
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var icon = TryIcon();
        if (icon is not null)
        {
            var img = new Image { Source = icon, Width = 64, Height = 64, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(img, "Ícone do Monitor SVN");
            DockPanel.SetDock(img, Dock.Left);
            head.Children.Add(img);
        }
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = AppInfo.Name, FontSize = 24, FontWeight = FontWeights.SemiBold });
        var verRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        var verText = new TextBlock { Text = "v" + AppInfo.Version, FontSize = 12, FontWeight = FontWeights.SemiBold };
        verText.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryBrush");
        var verBadge = new Border { Child = verText, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 2, 10, 2), VerticalAlignment = VerticalAlignment.Center };
        verBadge.SetResourceReference(Border.BackgroundProperty, "PrimarySoftBrush");
        System.Windows.Automation.AutomationProperties.SetName(verBadge, "Versão " + AppInfo.Version);
        var built = new TextBlock { Text = AppInfo.BuiltAt is { } bt ? "compilado em " + bt.ToString("dd/MM/yyyy HH:mm") : "", Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        built.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        verRow.Children.Add(verBadge);
        verRow.Children.Add(built);
        titles.Children.Add(verRow);
        head.Children.Add(titles);

        // ---- faixa de atualizacao
        var banner = BuildUpdateBanner();

        // ---- aba Informacoes
        var infoApp = new Grid();
        infoApp.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        infoApp.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        infoApp.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var appRow = 0;
        Line(infoApp, ref appRow, "Desenvolvedor", AppInfo.Developer);
        Line(infoApp, ref appRow, "Máquina", Environment.MachineName, copy: true);

        var infoFiles = new Grid();
        infoFiles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        infoFiles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        infoFiles.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var fileRow = 0;
        Line(infoFiles, ref fileRow, "Executável", AppInfo.ExePath, copy: true, folder: System.IO.Path.GetDirectoryName(AppInfo.ExePath));
        // SHA-256: estado "calculando" com barra fina; depois o hash e o botao Copiar
        var hashBox = new StackPanel();
        hashBox.Children.Add(_hash);
        hashBox.Children.Add(_hashProgress);
        _hashCopy.Click += (_, _) => CopyText(_hash.Text, "SHA-256 copiado.");
        System.Windows.Automation.AutomationProperties.SetName(_hashCopy, "Copiar SHA-256");
        infoFiles.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var hl = FieldLabel("SHA-256");
        hl.Margin = new Thickness(0, 6, 8, 6);
        Place(infoFiles, hl, 0, fileRow);
        hashBox.Margin = new Thickness(0, 6, 0, 6);
        Place(infoFiles, hashBox, 1, fileRow);
        _hashCopy.Margin = new Thickness(8, 2, 0, 2);
        Place(infoFiles, _hashCopy, 2, fileRow);
        fileRow++;
        Line(infoFiles, ref fileRow, "Pasta de dados", _dataFolder, copy: true, folder: _dataFolder);
        Line(infoFiles, ref fileRow, "Pasta de logs", AppLog.Folder, copy: true, folder: AppLog.Folder);

        var info = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        info.Children.Add(FieldLabel("Aplicativo"));
        info.Children.Add(Card(infoApp, new Thickness(0, 0, 0, 12)));
        info.Children.Add(FieldLabel("Arquivos"));
        info.Children.Add(Card(infoFiles, new Thickness(0)));
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_status, System.Windows.Automation.AutomationLiveSetting.Polite);
        info.Children.Add(_status);

        // ---- aba Atalhos: busca + teclas em etiquetas
        var search = new TextBox { Height = 30, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Filtra os atalhos pelo nome da tecla ou pelo que fazem. Esc limpa." };
        System.Windows.Automation.AutomationProperties.SetName(search, "Buscar atalho");
        var keysList = new StackPanel();
        void FillKeys()
        {
            keysList.Children.Clear();
            var q = search.Text.Trim();
            foreach (var (gesture, what) in Shortcuts.Help)
            {
                if (q.Length > 0 && !gesture.Contains(q, StringComparison.OrdinalIgnoreCase) && !what.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
                var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var chips = new WrapPanel();
                foreach (var part in gesture.Split(" / ", StringSplitOptions.RemoveEmptyEntries))
                    chips.Children.Add(KeyChip(part));
                Place(row, chips, 0, 0);
                Place(row, new TextBlock { Text = what, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }, 1, 0);
                keysList.Children.Add(row);
            }
            if (keysList.Children.Count == 0)
            {
                var none = new TextBlock { Text = "Nenhum atalho com esse texto.", Margin = new Thickness(0, 8, 0, 0) };
                none.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
                keysList.Children.Add(none);
            }
        }
        search.TextChanged += (_, _) => FillKeys();
        search.KeyDown += (_, e) => { if (e.Key == Key.Escape && search.Text.Length > 0) { search.Clear(); e.Handled = true; } };
        FillKeys();
        var keys = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        keys.Children.Add(search);
        keys.Children.Add(Card(keysList, new Thickness(0, 10, 0, 0)));

        var tabs = new TabControl();
        tabs.SetResourceReference(StyleProperty, "PageTabs");
        tabs.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "PageTab");
        tabs.Items.Add(new TabItem { Header = "Informações", Content = info });
        tabs.Items.Add(new TabItem { Header = "Atalhos", Content = keys });

        // ---- botoes
        _copyAll.Click += (_, _) =>
        {
            if (CopyText(InfoText(), null)) ShowCopied();
        };
        _copiedTimer.Tick += (_, _) => { _copiedTimer.Stop(); _copyAll.Content = "Copiar informações"; };
        System.Windows.Automation.AutomationProperties.SetName(_copyAll, "Copiar informações do aplicativo");
        var close = CloseButton(this);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(24, 12, 24, 16) };
        buttons.Children.Add(_copyAll);
        buttons.Children.Add(close);

        var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 0) };
        panel.Children.Add(head);
        panel.Children.Add(banner);
        panel.Children.Add(tabs);
        var scroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(buttons, 1);
        root.Children.Add(scroll);
        root.Children.Add(buttons);
        Content = root;

        KeyDown += (_, e) => { if (e.Key == Key.Escape && !e.Handled) { e.Handled = true; Close(); } };
        PreviewKeyDown += (_, e) =>
        {
            // Ctrl+C copia as informacoes, exceto quando se esta num campo de texto (ai copia o texto selecionado)
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && Keyboard.FocusedElement is not TextBox)
            {
                if (CopyText(InfoText(), null)) ShowCopied();
                e.Handled = true;
            }
        };

        Loaded += async (_, _) => await ShowHashAsync();
        Closed += (_, _) => { _cts.Cancel(); _copiedTimer.Stop(); };
    }

    private Border BuildUpdateBanner()
    {
        string text, fg, bg;
        Button? open = null;
        if (_newVersion is not null)
        {
            text = $"⚠ Nova versão v{_newVersion} disponível em {_newPath}. Feche o app e copie o arquivo novo.";
            (fg, bg) = ("WarningBrush", "WarningSoftBrush");
            if (_newPath is not null) open = OpenButton(System.IO.Path.GetDirectoryName(_newPath)!, "Abrir pasta", "Abrir a pasta da nova versão");
        }
        else if (string.IsNullOrWhiteSpace(_newPath))
        {
            text = "Para ser avisado de versão nova, configure a pasta de atualização na aba Configurações.";
            (fg, bg) = ("TextMutedBrush", "NeutralSoftBrush");
        }
        else
        {
            text = "✓ Você está na versão mais recente: nenhuma versão mais nova encontrada.";
            (fg, bg) = ("SuccessBrush", "SuccessSoftBrush");
        }
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
        t.SetResourceReference(TextBlock.ForegroundProperty, fg);
        var row = new DockPanel { LastChildFill = true };
        if (open is not null) { open.Margin = new Thickness(12, 0, 0, 0); DockPanel.SetDock(open, Dock.Right); row.Children.Add(open); }
        row.Children.Add(t);
        var box = new Border { Child = row, CornerRadius = new CornerRadius(6), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 4) };
        box.SetResourceReference(Border.BackgroundProperty, bg);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(box, System.Windows.Automation.AutomationLiveSetting.Polite);
        System.Windows.Automation.AutomationProperties.SetName(box, "Atualização: " + text);
        return box;
    }

    /// <summary>Linha da grade de informacoes: rotulo, valor (cortado com o texto inteiro no tooltip) e botoes Copiar / Abrir.</summary>
    private void Line(Grid grid, ref int row, string label, string value, bool copy = false, string? folder = null)
    {
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var l = FieldLabel(label);
        l.Margin = new Thickness(0, 6, 8, 6);
        Place(grid, l, 0, row);
        var v = new TextBlock { Text = value, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6, 0, 6), ToolTip = value };
        Place(grid, v, 1, row);
        if (copy || folder is not null)
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 2, 0, 2) };
            if (copy)
            {
                var c = new Button { Content = "Copiar", Height = 26, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 0) };
                System.Windows.Automation.AutomationProperties.SetName(c, "Copiar " + label);
                var captured = value;
                c.Click += (_, _) => CopyText(captured, label + " copiado.");
                actions.Children.Add(c);
            }
            if (folder is not null) actions.Children.Add(OpenButton(folder, "Abrir", "Abrir a pasta: " + label));
            Place(grid, actions, 2, row);
        }
        row++;
    }

    private static Border KeyChip(string key)
    {
        var t = new TextBlock { Text = key, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12, FontWeight = FontWeights.SemiBold };
        var b = new Border { Child = t, CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(0, 0, 6, 2), BorderThickness = new Thickness(1) };
        b.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
        b.SetResourceReference(Border.BorderBrushProperty, "BorderStrongBrush");
        return b;
    }

    private string InfoText() =>
        $"{AppInfo.Name} v{AppInfo.Version}{Environment.NewLine}Compilado em: {AppInfo.BuiltAt:dd/MM/yyyy HH:mm}{Environment.NewLine}" +
        $"Máquina: {Environment.MachineName}{Environment.NewLine}Executável: {AppInfo.ExePath}{Environment.NewLine}SHA-256: {_hash.Text}{Environment.NewLine}" +
        $"Dados: {_dataFolder}{Environment.NewLine}Logs: {AppLog.Folder}";

    /// <summary>Copia para a area de transferencia; com <paramref name="message"/> avisa no status. Devolve false se nao conseguiu.</summary>
    private bool CopyText(string text, string? message)
    {
        try
        {
            Clipboard.SetText(text);
            if (message is not null) _status.Text = message;
            return true;
        }
        catch (System.Runtime.InteropServices.COMException) { _status.Text = "Não foi possível acessar a área de transferência."; return false; }
    }

    private void ShowCopied()
    {
        _copyAll.Content = "✓ Copiado";
        _copiedTimer.Stop();
        _copiedTimer.Start();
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

    private Button OpenButton(string folder, string text, string name)
    {
        var b = new Button { Content = text, Height = 26, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0) };
        System.Windows.Automation.AutomationProperties.SetName(b, name);
        b.ToolTip = folder;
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
        try
        {
            _hash.Text = File.Exists(AppInfo.ExePath) ? await AppInfo.Sha256Async(AppInfo.ExePath, _cts.Token) : "—";
            _hashCopy.IsEnabled = File.Exists(AppInfo.ExePath);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _hash.Text = "não foi possível ler o executável"; }
        finally { _hashProgress.Visibility = Visibility.Collapsed; }
    }
}
