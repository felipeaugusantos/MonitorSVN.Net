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
/// Se um banco modelo (MySQL) for escolhido, confere os ADD COLUMN de cada script com a estrutura dele.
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
    private readonly ListBox _folders = new() { Height = 120 };
    private const string NoCompare = "(não comparar com o banco)";
    private readonly TextBox _host = new() { Width = 170, Height = 32, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "IP ou nome do servidor MySQL." };
    private readonly TextBox _port = new() { Width = 70, Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBox _user = new() { Width = 130, Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly PasswordBox _pass = new() { Width = 150, Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly ComboBox _db = new() { Width = 220, Height = 32, ToolTip = "Banco modelo da versão. O app só lê a estrutura (information_schema), nunca altera o banco." };
    private readonly Button _connect = new() { Content = "Conectar", Width = 100, Height = 32, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBox _detail = new() { Height = 110, IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new System.Windows.Media.FontFamily("Consolas"), Margin = new Thickness(0, 8, 0, 0) };
    private readonly DataGrid _grid = ResumoWindow.NewGrid(double.PositiveInfinity);
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button _scan = new() { Content = "Varrer", Width = 110, Height = 34, IsDefault = true };
    private readonly CheckBox _incUnverif = new() { Content = "Incluir no .sql os comandos que não dá para conferir", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0),
        ToolTip = "INSERT, UPDATE e outros comandos que não dá para conferir pela estrutura do banco. Vão numa seção própria, no fim do arquivo, para você revisar." };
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
        Height = 900;
        MinWidth = 820;
        MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "SurfaceBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        ThemeManager.Attach(this);

        _root.Text = settings.ScriptsRoot;
        _sub.Text = settings.ScriptsSubfolder;
        _host.Text = settings.MySqlHost;
        _port.Text = settings.MySqlPort.ToString();
        _user.Text = settings.MySqlUser;
        _pass.Password = settings.MySqlPassword;
        _db.Items.Add(NoCompare);
        _db.SelectedIndex = 0;
        _connect.Click += async (_, _) => await ConnectAsync();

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

        ResumoWindow.AddColumn(_grid, "Situação", nameof(ScriptRow.Status), 110);
        ResumoWindow.AddColumn(_grid, "Versão", nameof(ScriptRow.Version), 160);
        ResumoWindow.AddColumn(_grid, "Script", nameof(ScriptRow.Name), 170);
        ResumoWindow.AddColumn(_grid, "Tamanho", nameof(ScriptRow.SizeText), 80);
        _grid.Columns.Add(new DataGridTextColumn { Header = "Comandos", Binding = new System.Windows.Data.Binding(nameof(ScriptRow.Summary)), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _grid.VerticalAlignment = VerticalAlignment.Stretch;
        _grid.SelectionChanged += (_, _) => ShowDetail();
        _detail.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        _detail.SetResourceReference(ForegroundProperty, "TextBrush");

        _scan.SetResourceReference(StyleProperty, "PrimaryButton");
        _scan.Click += async (_, _) => await ScanAsync();
        _csv.Click += (_, _) => ExportCsv();
        _sql.Click += (_, _) => ExportSql();
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

        var close = new Button { Content = "Fechar", Width = 90, Height = 34, IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(_scan);
        buttons.Children.Add(new Border { Width = 16 });
        buttons.Children.Add(_incUnverif);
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

        TextBlock Small(string t, Thickness m)
        {
            var l = new TextBlock { Text = t, VerticalAlignment = VerticalAlignment.Center, Margin = m };
            l.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            return l;
        }
        var dbRow = new StackPanel { Orientation = Orientation.Horizontal };
        dbRow.Children.Add(_host);
        dbRow.Children.Add(Small("porta", new Thickness(10, 0, 4, 0)));
        dbRow.Children.Add(_port);
        dbRow.Children.Add(Small("usuário", new Thickness(10, 0, 4, 0)));
        dbRow.Children.Add(_user);
        dbRow.Children.Add(Small("senha", new Thickness(10, 0, 4, 0)));
        dbRow.Children.Add(_pass);
        dbRow.Children.Add(_connect);
        var dbPick = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        dbPick.Children.Add(Small("banco modelo", new Thickness(0, 0, 8, 0)));
        dbPick.Children.Add(_db);

        var top = new StackPanel();
        top.Children.Add(Lbl("Pasta das versões (cada subpasta é uma versão)"));
        top.Children.Add(rootRow);
        top.Children.Add(Lbl("Subpasta dos scripts em cada versão", 10));
        top.Children.Add(subRow);
        top.Children.Add(Lbl("Versões a varrer", 10));
        top.Children.Add(_folders);
        top.Children.Add(marks);
        top.Children.Add(Lbl("Servidor MySQL (opcional: compara os ADD de coluna com o banco modelo)", 10));
        top.Children.Add(dbRow);
        top.Children.Add(dbPick);

        var root = new Grid { Margin = new Thickness(20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_grid, 1);
        _grid.Margin = new Thickness(0, 12, 0, 0);
        Grid.SetRow(_detail, 2);
        Grid.SetRow(_status, 3);
        Grid.SetRow(buttons, 4);
        root.Children.Add(top);
        root.Children.Add(_grid);
        root.Children.Add(_detail);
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

    private string? SelectedDatabase => _db.SelectedItem is string d && d != NoCompare ? d : null;

    private int PortValue => int.TryParse(_port.Text, out var p) && p is > 0 and < 65536 ? p : 3306;

    private async Task ConnectAsync()
    {
        if (string.IsNullOrWhiteSpace(_host.Text)) { SetStatus("Informe o servidor (IP) do MySQL."); return; }
        _connect.IsEnabled = false;
        SetStatus("Conectando ao MySQL…");
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var dbs = await MySqlSchema.ListDatabasesAsync(_host.Text, PortValue, _user.Text, _pass.Password, cts.Token);
            var keep = _settings.MySqlDatabase;
            _db.Items.Clear();
            _db.Items.Add(NoCompare);
            foreach (var d in dbs) _db.Items.Add(d);
            _db.SelectedItem = dbs.Contains(keep, StringComparer.OrdinalIgnoreCase) ? dbs.First(d => string.Equals(d, keep, StringComparison.OrdinalIgnoreCase)) : NoCompare;
            SetStatus($"Conectado. {dbs.Count} banco(s): escolha o banco modelo da versão e clique em Varrer.");
        }
        catch (Exception ex)
        {
            AppLog.Warn("Conexão com o MySQL falhou.", ex);
            SetStatus("Não foi possível conectar ao MySQL: " + ex.Message);
        }
        finally
        {
            Mouse.OverrideCursor = null;
            _connect.IsEnabled = true;
        }
    }

    private void ShowDetail()
    {
        _detail.Text = _grid.SelectedItem is ScriptRow { Check: { } check } ? ScriptChecker.Describe(check)
            : _grid.SelectedItem is ScriptRow { Duplicate: true } ? "Duplicado: já aparece antes, com o mesmo nome e tamanho."
            : "";
    }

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
        _settings.MySqlHost = _host.Text.Trim();
        _settings.MySqlPort = int.TryParse(_port.Text, out var port) && port is > 0 and < 65536 ? port : 3306;
        _settings.MySqlUser = _user.Text.Trim();
        _settings.MySqlPassword = _pass.Password;
        _settings.MySqlDatabase = SelectedDatabase ?? "";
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
        var database = SelectedDatabase;
        var host = _host.Text;
        var port = PortValue;
        var user = _user.Text;
        var pass = _pass.Password;

        _scan.IsEnabled = false;
        _csv.IsEnabled = _sql.IsEnabled = false;
        _grid.ItemsSource = null;
        SetStatus("Varrendo as pastas…");
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var problems = new List<string>();
            _rows = await Task.Run(() => ScriptScanner.Scan(root, chosen, sub, problems, ct), ct);
            if (database is not null)
            {
                SetStatus($"Lendo a estrutura do banco {database}…");
                var schema = await MySqlSchema.LoadAsync(host, port, user, pass, database, ct);
                await Task.Run(() =>
                {
                    foreach (var r in _rows.Where(r => !r.Duplicate))
                    {
                        try { r.Check = ScriptChecker.Check(r.ReadText(), schema); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add($"{r.Name}: {ex.Message}"); }
                    }
                    ScriptChecker.MarkRepeated(_rows);
                }, ct);
            }
            _grid.ItemsSource = _rows;
            var toRun = _rows.Count(r => r.NeedsRun());
            var text = database is null
                ? $"{_rows.Count} script(s) em {chosen.Count} versão(ões): {toRun} a rodar, {_rows.Count - toRun} duplicado(s) (mesmo nome e tamanho). Sem comparar com o banco."
                : $"{_rows.Count} script(s) em {chosen.Count} versão(ões), comparados com o banco {database}: {toRun} a rodar, " +
                  $"{_rows.Count(r => r.Check?.StatusText == "Já aplicado")} já aplicado(s), {_rows.Count(r => r.Check?.StatusText == "Divergente")} divergente(s), " +
                  $"{_rows.Count(r => r.Duplicate)} duplicado(s).";
            if (problems.Count > 0) text += Environment.NewLine + string.Join(" | ", problems);
            SetStatus(text);
            _csv.IsEnabled = _rows.Count > 0;
            _sql.IsEnabled = toRun > 0;
            _detail.Text = "";
            AppLog.Info($"Scripts a rodar: {_rows.Count} em {chosen.Count} versão(ões), {toRun} a rodar, {problems.Count} problema(s).");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (database is not null && ex is not IOException)
        {
            AppLog.Warn("Comparação com o banco falhou.", ex);
            SetStatus("Não foi possível ler o banco " + database + ": " + ex.Message);
        }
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
            var data = ScriptScanner.Combine(_rows, problems, _incUnverif.IsChecked == true);
            File.WriteAllBytes(dlg.FileName, data);
            var text = $"Gravado em {dlg.FileName} ({_rows.Count(r => r.NeedsRun(_incUnverif.IsChecked == true))} script(s)).";
            if (problems.Count > 0) text += Environment.NewLine + "Não leu: " + string.Join(" | ", problems);
            SetStatus(text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatus("Não foi possível gravar o .sql: " + ex.Message); }
    }
}
