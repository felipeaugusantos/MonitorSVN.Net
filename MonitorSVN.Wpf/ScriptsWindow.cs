using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using MonitorSVN.Models;
using MonitorSVN.Services;

namespace MonitorSVN;

/// <summary>
/// Scripts a rodar: o usuario informa a pasta que tem uma subpasta por versao, marca quais versoes entram e a tela
/// varre os .sql (pasta SCRIPTS de cada uma), mostrando o que rodar e o que e duplicado (mesmo nome e tamanho).
/// Exporta CSV e gera um .sql unico com o que falta rodar.
/// </summary>
public sealed class ScriptsWindow : Window
{
    private sealed class FolderItem
    {
        public string Name { get; init; } = "";
        public bool Checked { get; set; }
    }

    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly TextBox _root = new() { Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _sub = new() { Width = 120, Height = 32, VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "Subpasta de cada versão onde ficam os .sql. Vazio = a própria pasta da versão." };
    private readonly ListBox _folders = new() { Height = 150 };
    private readonly DataGrid _grid = ResumoWindow.NewGrid(double.PositiveInfinity);
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button _scan = new() { Content = "Varrer", Width = 110, Height = 34, IsDefault = true };
    private readonly Button _csv = new() { Content = "Exportar CSV", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
    private readonly Button _sql = new() { Content = "Gerar .sql único", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
    private List<ScriptRow> _rows = new();
    private CancellationTokenSource? _cts;

    public ScriptsWindow(Window owner, AppSettings settings, Action save)
    {
        _settings = settings;
        _save = save;
        Owner = owner;
        Title = "Scripts a rodar";
        Width = 1000;
        Height = 760;
        MinWidth = 760;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "SurfaceBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        ThemeManager.Attach(this);

        _root.Text = settings.ScriptsRoot;
        _sub.Text = settings.ScriptsSubfolder;

        var browse = new Button { Content = "Procurar…", Width = 100, Height = 32, Margin = new Thickness(8, 0, 0, 0) };
        browse.Click += (_, _) => Browse();
        var load = new Button { Content = "Listar pastas", Width = 110, Height = 32, Margin = new Thickness(8, 0, 0, 0) };
        load.Click += (_, _) => LoadFolders();

        var rootRow = new Grid();
        rootRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rootRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rootRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(browse, 1);
        Grid.SetColumn(load, 2);
        rootRow.Children.Add(_root);
        rootRow.Children.Add(browse);
        rootRow.Children.Add(load);

        _folders.ItemTemplate = FolderTemplate();
        var all = new Button { Content = "Marcar todas", Height = 28, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 6, 8, 0) };
        var none = new Button { Content = "Desmarcar todas", Height = 28, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 6, 0, 0) };
        all.Click += (_, _) => SetAll(true);
        none.Click += (_, _) => SetAll(false);
        var marks = new StackPanel { Orientation = Orientation.Horizontal };
        marks.Children.Add(all);
        marks.Children.Add(none);

        ResumoWindow.AddColumn(_grid, "Situação", nameof(ScriptRow.Status), 90);
        ResumoWindow.AddColumn(_grid, "Versão", nameof(ScriptRow.Version), 200);
        ResumoWindow.AddColumn(_grid, "Script", nameof(ScriptRow.Name), 220);
        ResumoWindow.AddColumn(_grid, "Tamanho (bytes)", nameof(ScriptRow.SizeText), 120);
        _grid.Columns.Add(new DataGridTextColumn { Header = "Caminho", Binding = new System.Windows.Data.Binding(nameof(ScriptRow.Path)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _grid.VerticalAlignment = VerticalAlignment.Stretch;

        _scan.SetResourceReference(StyleProperty, "PrimaryButton");
        _scan.Click += async (_, _) => await ScanAsync();
        _csv.Click += (_, _) => ExportCsv();
        _sql.Click += (_, _) => ExportSql();
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

        var close = new Button { Content = "Fechar", Width = 90, Height = 34, IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(_scan);
        buttons.Children.Add(new Border { Width = 16 });
        buttons.Children.Add(_csv);
        buttons.Children.Add(_sql);
        buttons.Children.Add(close);

        TextBlock Lbl(string t, double top = 0)
        {
            var l = new TextBlock { Text = t, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, top, 0, 4) };
            l.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            return l;
        }

        var subRow = new StackPanel { Orientation = Orientation.Horizontal };
        subRow.Children.Add(_sub);

        var top = new StackPanel();
        top.Children.Add(Lbl("Pasta das versões (cada subpasta é uma versão)"));
        top.Children.Add(rootRow);
        top.Children.Add(Lbl("Subpasta dos scripts em cada versão", 10));
        top.Children.Add(subRow);
        top.Children.Add(Lbl("Versões a varrer", 10));
        top.Children.Add(_folders);
        top.Children.Add(marks);

        var root = new Grid { Margin = new Thickness(20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_grid, 1);
        _grid.Margin = new Thickness(0, 12, 0, 0);
        Grid.SetRow(_status, 2);
        Grid.SetRow(buttons, 3);
        root.Children.Add(top);
        root.Children.Add(_grid);
        root.Children.Add(_status);
        root.Children.Add(buttons);
        Content = root;

        Loaded += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_root.Text)) LoadFolders();
            SetStatus("Informe a pasta das versões, marque as que entram e clique em Varrer.");
        };
        Closed += (_, _) => { _cts?.Cancel(); Persist(); };
    }

    private static DataTemplate FolderTemplate()
    {
        var factory = new FrameworkElementFactory(typeof(CheckBox));
        factory.SetBinding(ContentControl.ContentProperty, new System.Windows.Data.Binding(nameof(FolderItem.Name)));
        factory.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
            new System.Windows.Data.Binding(nameof(FolderItem.Checked)) { Mode = System.Windows.Data.BindingMode.TwoWay });
        factory.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 2, 2, 2));
        return new DataTemplate { VisualTree = factory };
    }

    private void SetStatus(string text) => _status.Text = text;

    private IEnumerable<FolderItem> Items => _folders.Items.OfType<FolderItem>();

    private void SetAll(bool value)
    {
        foreach (var i in Items) i.Checked = value;
        _folders.Items.Refresh();
    }

    private void Browse()
    {
        var dlg = new OpenFolderDialog { Title = "Pasta que tem uma subpasta por versão" };
        if (Directory.Exists(_root.Text)) dlg.InitialDirectory = _root.Text;
        if (dlg.ShowDialog(this) != true) return;
        _root.Text = dlg.FolderName;
        LoadFolders();
    }

    private void LoadFolders()
    {
        var path = _root.Text.Trim();
        _folders.Items.Clear();
        if (!Directory.Exists(path))
        {
            SetStatus("A pasta não existe ou não está acessível: " + path);
            return;
        }
        var saved = new HashSet<string>(_settings.ScriptsFolders, StringComparer.OrdinalIgnoreCase);
        var same = string.Equals(path, _settings.ScriptsRoot, StringComparison.OrdinalIgnoreCase);
        foreach (var name in ScriptScanner.ListFolders(path))
            _folders.Items.Add(new FolderItem { Name = name, Checked = same && saved.Contains(name) });
        SetStatus(_folders.Items.Count == 0 ? "Não há subpastas nessa pasta." : $"{_folders.Items.Count} pasta(s). Marque as versões e clique em Varrer.");
    }

    private void Persist()
    {
        _settings.ScriptsRoot = _root.Text.Trim();
        _settings.ScriptsSubfolder = _sub.Text.Trim();
        if (_folders.Items.Count > 0)
            _settings.ScriptsFolders = Items.Where(i => i.Checked).Select(i => i.Name).ToList();
        _save();
    }

    private async Task ScanAsync()
    {
        var chosen = Items.Where(i => i.Checked).Select(i => i.Name).ToList();
        if (chosen.Count == 0) { SetStatus("Marque ao menos uma versão."); return; }
        Persist();
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var root = _root.Text.Trim();
        var sub = _sub.Text.Trim();

        _scan.IsEnabled = false;
        _csv.IsEnabled = _sql.IsEnabled = false;
        _grid.ItemsSource = null;
        SetStatus("Varrendo as pastas…");
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var problems = new List<string>();
            _rows = await Task.Run(() => ScriptScanner.Scan(root, chosen, sub, problems, ct), ct);
            _grid.ItemsSource = _rows;
            var toRun = _rows.Count(r => !r.Duplicate);
            var text = $"{_rows.Count} script(s) em {chosen.Count} versão(ões): {toRun} a rodar, {_rows.Count - toRun} duplicado(s) (mesmo nome e tamanho).";
            if (problems.Count > 0) text += Environment.NewLine + string.Join(" | ", problems);
            SetStatus(text);
            _csv.IsEnabled = _rows.Count > 0;
            _sql.IsEnabled = toRun > 0;
            AppLog.Info($"Scripts a rodar: {_rows.Count} em {chosen.Count} versão(ões), {toRun} a rodar, {problems.Count} problema(s).");
        }
        catch (OperationCanceledException) { }
        finally
        {
            Mouse.OverrideCursor = null;
            _scan.IsEnabled = true;
        }
    }

    private void ExportCsv()
    {
        var dlg = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "scripts_a_rodar.csv" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dlg.FileName, ScriptScanner.ToCsv(_rows), new System.Text.UTF8Encoding(true));
            SetStatus("CSV gravado em " + dlg.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus("Não foi possível gravar o CSV: " + ex.Message); }
    }

    private void ExportSql()
    {
        var dlg = new SaveFileDialog { Filter = "Script SQL (*.sql)|*.sql", FileName = "scripts_a_rodar.sql" };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var problems = new List<string>();
            var data = ScriptScanner.Combine(_rows, problems);
            File.WriteAllBytes(dlg.FileName, data);
            var text = $"Gravado em {dlg.FileName} ({_rows.Count(r => !r.Duplicate)} script(s)).";
            if (problems.Count > 0) text += Environment.NewLine + "Não leu: " + string.Join(" | ", problems);
            SetStatus(text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus("Não foi possível gravar o .sql: " + ex.Message); }
    }
}
