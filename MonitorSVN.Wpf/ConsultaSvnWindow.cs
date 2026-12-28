using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using MonitorSVN.Models;
using MonitorSVN.Services;
using static MonitorSVN.UiKit;

namespace MonitorSVN;

/// <summary>
/// Consulta SVN: procura commits no SVN, ao vivo, nos diretorios configurados. Por numero da revisao ou por texto
/// (mensagem, autor, caminho), e mostra revisao, data, autor, versao e mensagem; o detalhe do commit tem a mensagem
/// inteira e os arquivos alterados. So le o SVN: nada e gravado.
/// </summary>
public sealed class ConsultaSvnWindow : Window
{
    private static readonly (string Text, int Days)[] Periods =
        { ("7 dias", 7), ("30 dias", 30), ("90 dias", 90), ("180 dias", 180), ("1 ano", 365) };

    private readonly AppSettings _settings;
    private readonly TextBox _query = new() { Height = 32, VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "Número da revisão (507109 ou r507109) ou um texto: procura na mensagem do commit, no autor e nos caminhos. Vazio = os commits mais novos." };
    private readonly Button _search = new() { Content = "Consultar", Width = 110, Height = 32, IsDefault = true, Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _cancel = new() { Content = "Cancelar", Width = 90, Height = 32, Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
    private readonly StackPanel _periodRow = new() { Orientation = Orientation.Horizontal };
    private readonly Dictionary<int, Button> _periodButtons = new();
    private readonly ProgressBar _progress = new() { Height = 3, IsIndeterminate = true, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
    private readonly DataGrid _grid = ResumoWindow.NewGrid(double.PositiveInfinity);
    private readonly TextBlock _summary = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly WrapPanel _chips = new() { Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _limitText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _problemText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border _limitBanner;
    private readonly Border _problemBanner;
    private readonly TextBlock _empty = new() { HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 460 };
    private readonly Button _retry = new() { Content = "Tentar de novo", Height = 30, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly StackPanel _emptyPanel = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _detailTitle = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _detailMeta = new() { FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBox _message = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Height = double.NaN, VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(8, 6, 8, 6) };
    private readonly TextBox _files = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 12,
        Height = double.NaN, VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(8, 6, 8, 6) };
    private readonly TextBlock _filesLabel = new() { Text = "Arquivos alterados", FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) };
    private readonly Button _copyRev = new() { Content = "Copiar revisão", Height = 30, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };
    private readonly Button _copyMsg = new() { Content = "Copiar mensagem", Height = 30, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };
    private readonly Button _jenkins = new() { Content = "Abrir no Jenkins ▾", Height = 30, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(8, 0, 0, 0), IsEnabled = false };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private CancellationTokenSource? _cts;
    private int _days = 30;
    private string? _versionFilter;
    private List<SvnCommitRow> _rows = new();
    private ListCollectionView? _view;
    private DateTime _startedAt;
    private bool _busy;

    public ConsultaSvnWindow(Window owner, AppSettings settings)
    {
        _settings = settings;
        _limitBanner = Banner("WarningSoftBrush", "WarningBrush", _limitText);
        _problemBanner = Banner("DangerSoftBrush", "DangerBrush", _problemText);
        UiKit.StyleTool(this, "Consulta SVN", 1100, 700, 800, 480);

        // ---- busca: campo, consultar/cancelar, periodo em botoes e exemplos
        var label = new TextBlock { Text = "Revisão ou texto", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var bar = new Grid();
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_search, 1);
        Grid.SetColumn(_cancel, 2);
        bar.Children.Add(_query);
        bar.Children.Add(_search);
        bar.Children.Add(_cancel);

        var options = new DockPanel { Margin = new Thickness(0, 8, 0, 0), LastChildFill = true };
        var periodLabel = new TextBlock { Text = "Período", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        periodLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _periodRow.Children.Add(periodLabel);
        foreach (var (text, days) in Periods)
        {
            var b = new Button { Content = text, Height = 26, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 6, 0), FontSize = 12,
                ToolTip = "Até onde olhar para trás na busca por texto e na lista dos mais novos. Não vale para o número da revisão." };
            var d = days;
            b.Click += (_, _) => { _days = d; UpdatePeriodButtons(); };
            _periodButtons[days] = b;
            _periodRow.Children.Add(b);
        }
        UpdatePeriodButtons();
        var examples = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var exLabel = new TextBlock { Text = "Exemplos", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), FontSize = 12 };
        exLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        examples.Children.Add(exLabel);
        foreach (var ex in new[] { "507109", "r507109", "DDL", "fechamento" })
        {
            var chip = new Button { Content = ex, Height = 26, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 0), FontSize = 12,
                FontFamily = new System.Windows.Media.FontFamily("Consolas"), ToolTip = "Preenche a busca com este exemplo" };
            var text = ex;
            chip.Click += (_, _) => { _query.Text = text; _query.Focus(); _query.CaretIndex = text.Length; };
            System.Windows.Automation.AutomationProperties.SetName(chip, "Exemplo de busca " + ex);
            examples.Children.Add(chip);
        }
        DockPanel.SetDock(examples, Dock.Right);
        options.Children.Add(examples);
        options.Children.Add(_periodRow);

        // ---- resumo, chips de versao e faixas de aviso
        _summary.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var summaryBox = new StackPanel { Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
        summaryBox.Children.Add(_summary);
        summaryBox.Children.Add(_chips);
        _summaryBox = summaryBox;

        // ---- grade
        var revStyle = new Style(typeof(TextBlock));
        revStyle.Setters.Add(new Setter(TextBlock.FontFamilyProperty, new System.Windows.Media.FontFamily("Consolas")));
        revStyle.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.SemiBold));
        _grid.Columns.Add(new DataGridTextColumn { Header = "Revisão", Binding = new Binding(nameof(SvnCommitRow.Revision)), Width = 90, ElementStyle = revStyle });
        _grid.Columns.Add(new DataGridTextColumn { Header = "Data", Binding = new Binding(nameof(SvnCommitRow.WhenText)), Width = 120, SortMemberPath = nameof(SvnCommitRow.Timestamp) });
        ResumoWindow.AddColumn(_grid, "Autor", nameof(SvnCommitRow.Author), 140);
        _grid.Columns.Add(new DataGridTemplateColumn { Header = "Versão", CellTemplate = VersionTemplate(), Width = 210, SortMemberPath = nameof(SvnCommitRow.Versions) });
        var msgStyle = new Style(typeof(TextBlock));
        msgStyle.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
        msgStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        msgStyle.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, 38.0));
        msgStyle.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        msgStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(nameof(SvnCommitRow.Message))));
        _grid.Columns.Add(new DataGridTextColumn { Header = "Mensagem", Binding = new Binding(nameof(SvnCommitRow.MessageFirstLine)), Width = new DataGridLength(1, DataGridLengthUnitType.Star), ElementStyle = msgStyle });
        _grid.RowHeight = double.NaN;
        _grid.MinRowHeight = 32;
        _grid.VerticalAlignment = VerticalAlignment.Stretch;
        _grid.SelectionChanged += (_, _) => OnSelected();
        _grid.MouseDoubleClick += (_, _) => CopyRevision();
        _grid.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && _grid.SelectedItem is SvnCommitRow) { CopyRevision(); e.Handled = true; }
        };

        // estado vazio sobre a grade
        _empty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _emptyPanel.Children.Add(_empty);
        _emptyPanel.Children.Add(_retry);
        var listArea = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        listArea.Children.Add(_grid);
        _emptyPanel.IsHitTestVisible = true;
        listArea.Children.Add(_emptyPanel);

        // ---- detalhe
        _detailMeta.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var detailHead = new DockPanel { Margin = new Thickness(0, 0, 0, 6), LastChildFill = true };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        actions.Children.Add(_jenkins);
        actions.Children.Add(_copyRev);
        actions.Children.Add(_copyMsg);
        DockPanel.SetDock(actions, Dock.Right);
        var titles = new StackPanel();
        titles.Children.Add(_detailTitle);
        titles.Children.Add(_detailMeta);
        detailHead.Children.Add(actions);
        detailHead.Children.Add(titles);
        _message.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        _files.SetResourceReference(BackgroundProperty, "SurfaceBrush");
        var msgLabel = new TextBlock { Text = "Mensagem", FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) };
        msgLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _filesLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Place(body, msgLabel, 0, 0);
        Place(body, _message, 0, 1);
        Place(body, _filesLabel, 2, 0);
        Place(body, _files, 2, 1);
        var detail = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        detail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        detail.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Place(detail, detailHead, 0, 0);
        Place(detail, body, 0, 1);

        // ---- rodape
        var close = CloseButton(this);
        var footer = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        Grid.SetColumn(close, 1);
        footer.Children.Add(_status);
        footer.Children.Add(close);

        var root = new Grid { Margin = new Thickness(20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                       // 0 rotulo
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                       // 1 campo e botoes
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                       // 2 periodo e exemplos
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                       // 3 progresso
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                       // 4 resumo e chips
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                       // 5 avisos
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star), MinHeight = 120 }); // 6 tabela
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 150 }); // 7 detalhe
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });                                       // 8 rodape
        var banners = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        banners.Children.Add(_limitBanner);
        banners.Children.Add(_problemBanner);
        Place(root, label, 0, 0);
        Place(root, bar, 0, 1);
        Place(root, options, 0, 2);
        Place(root, _progress, 0, 3);
        Place(root, summaryBox, 0, 4);
        Place(root, banners, 0, 5);
        Place(root, listArea, 0, 6);
        Place(root, detail, 0, 7);
        Place(root, footer, 0, 8);
        // cabecalho padrao no topo; o restante ocupa o espaco que sobra
        var page = new DockPanel { LastChildFill = true };
        var head = Header("Consulta SVN", "Procura commits nos diretórios monitorados, ao vivo, por revisão ou por texto. Só lê o SVN.");
        head.Margin = new Thickness(20, 20, 20, 0);
        DockPanel.SetDock(head, Dock.Top);
        page.Children.Add(head);
        page.Children.Add(root);
        Content = page;

        // ---- eventos
        _search.SetResourceReference(StyleProperty, "PrimaryButton");
        _search.Click += async (_, _) => await SearchAsync();
        _cancel.Click += (_, _) => _cts?.Cancel();
        _retry.Click += async (_, _) => await SearchAsync();
        _copyRev.Click += (_, _) => CopyRevision();
        _copyMsg.Click += (_, _) => CopyMessage();
        _jenkins.Click += (_, _) => OpenJenkins();
        _clock.Tick += (_, _) => UpdateElapsed();
        _query.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) e.Handled = true;   // Enter e tratado pelo botao padrao
            else if (e.Key == Key.Escape && _query.Text.Length > 0 && !_busy) { _query.Clear(); e.Handled = true; }
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { _query.Focus(); _query.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.Escape && _busy) { _cts?.Cancel(); e.Handled = true; }   // Esc cancela a consulta; sem consulta, fecha a janela
        };
        foreach (var (el, name) in new (DependencyObject, string)[]
        {
            (_query, "Revisão ou texto"), (_search, "Consultar o SVN"), (_cancel, "Cancelar a consulta"), (_grid, "Commits encontrados"),
            (_message, "Mensagem do commit"), (_files, "Arquivos alterados pelo commit"), (_copyRev, "Copiar número da revisão"),
            (_copyMsg, "Copiar mensagem do commit"), (_jenkins, "Abrir a versão do commit no Jenkins"), (_retry, "Tentar a consulta de novo"),
        })
            System.Windows.Automation.AutomationProperties.SetName(el, name);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_status, System.Windows.Automation.AutomationLiveSetting.Polite);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(_summary, System.Windows.Automation.AutomationLiveSetting.Polite);

        ShowInitial();
        OnSelected();
        Loaded += (_, _) => _query.Focus();
        Closed += (_, _) => { _cts?.Cancel(); _clock.Stop(); };
    }

    private readonly StackPanel _summaryBox;

    private static Border Banner(string bg, string fg, TextBlock text)
    {
        text.SetResourceReference(TextBlock.ForegroundProperty, fg);
        var b = new Border { Child = text, CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 6), Visibility = Visibility.Collapsed };
        b.SetResourceReference(Border.BackgroundProperty, bg);
        System.Windows.Automation.AutomationProperties.SetLiveSetting(b, System.Windows.Automation.AutomationLiveSetting.Polite);
        return b;
    }

    /// <summary>Versao em etiqueta (as varias versoes de um commit ficam juntas, separadas por virgula).</summary>
    private static DataTemplate VersionTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border), "Pill");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        border.SetValue(Border.PaddingProperty, new Thickness(10, 1, 10, 1));
        border.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
        border.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.SetResourceReference(Border.BackgroundProperty, "PrimarySoftBrush");
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(nameof(SvnCommitRow.Versions)));
        text.SetValue(TextBlock.FontSizeProperty, 11.5);
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        text.SetBinding(FrameworkElement.ToolTipProperty, new Binding(nameof(SvnCommitRow.Versions)));
        text.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryBrush");
        border.AppendChild(text);
        var tpl = new DataTemplate { VisualTree = border };
        // sem versao reconhecida: sem etiqueta
        var none = new DataTrigger { Binding = new Binding(nameof(SvnCommitRow.Versions)), Value = "" };
        none.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "Pill"));
        tpl.Triggers.Add(none);
        return tpl;
    }

    private void UpdatePeriodButtons()
    {
        foreach (var (days, b) in _periodButtons)
        {
            if (days == _days) b.SetResourceReference(StyleProperty, "PrimaryButton"); else b.ClearValue(StyleProperty);
            System.Windows.Automation.AutomationProperties.SetName(b, $"Período: {b.Content}{(days == _days ? " (selecionado)" : "")}");
        }
    }

    private void SetStatus(string text) => _status.Text = text;

    private void ShowEmpty(string text, bool retry = false)
    {
        _empty.Text = text;
        _retry.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        _emptyPanel.Visibility = Visibility.Visible;
    }

    private void ShowInitial()
    {
        _summaryBox.Visibility = Visibility.Collapsed;
        ShowEmpty("Digite um número de revisão (507109 ou r507109) ou um texto e clique em Consultar.\nDeixe vazio para ver os commits mais novos.");
        SetStatus("");
    }

    private void UpdateElapsed()
    {
        var s = (int)(DateTime.Now - _startedAt).TotalSeconds;
        SetStatus($"Consultando o SVN… {s} s");
    }

    private async Task SearchAsync()
    {
        if (_busy) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _busy = true;

        var text = _query.Text.Trim();
        var days = _days;
        _search.IsEnabled = false;
        _cancel.Visibility = Visibility.Visible;
        _progress.Visibility = Visibility.Visible;
        _limitBanner.Visibility = _problemBanner.Visibility = Visibility.Collapsed;
        _grid.ItemsSource = null;
        _rows = new();
        _versionFilter = null;
        _emptyPanel.Visibility = Visibility.Collapsed;
        _summaryBox.Visibility = Visibility.Collapsed;
        _startedAt = DateTime.Now;
        _clock.Start();
        UpdateElapsed();
        try
        {
            var result = await SvnQuery.RunAsync(new SvnClient(_settings.SvnExecutable), _settings, text, days, SvnQuery.DefaultLimit, ct);
            _rows = result.Rows;
            ShowResult(text, days, result);
            AppLog.Info($"Consulta SVN: '{text}' ({days} dias) -> {result.Rows.Count} commit(s), {result.Problems.Count} problema(s).");
        }
        catch (OperationCanceledException)
        {
            if (IsLoaded) { ShowEmpty("Consulta cancelada."); SetStatus("Consulta cancelada."); }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Xml.XmlException)
        {
            AppLog.Warn("Consulta SVN falhou.", ex);
            ShowEmpty("Não foi possível consultar o SVN:\n" + ex.Message, retry: true);
            SetStatus("Não foi possível consultar o SVN: " + ex.Message);
        }
        finally
        {
            _clock.Stop();
            _busy = false;
            _search.IsEnabled = true;
            _cancel.Visibility = Visibility.Collapsed;
            _progress.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowResult(string text, int days, SvnQueryResult result)
    {
        var rows = result.Rows;
        if (result.Problems.Count > 0)
        {
            _problemText.Text = "Falhou em: " + string.Join(" | ", result.Problems);
            _problemBanner.Visibility = Visibility.Visible;
        }
        if (rows.Count >= SvnQuery.DefaultLimit)
        {
            _limitText.Text = $"Mostrando só os {SvnQuery.DefaultLimit} commits mais novos. Afine a busca (texto mais específico ou período menor) para ver os outros.";
            _limitBanner.Visibility = Visibility.Visible;
        }
        if (rows.Count == 0)
        {
            _summaryBox.Visibility = Visibility.Collapsed;
            ShowEmpty(SvnQuery.TryParseRevision(text, out var r)
                ? $"A revisão {r} não alterou nenhum dos diretórios monitorados."
                : $"Nenhum commit encontrado nos últimos {PeriodText(days)}.\nTente um período maior ou outro texto.");
            SetStatus(result.Problems.Count > 0 ? "A consulta falhou em algum diretório." : "Nenhum commit encontrado.");
            return;
        }
        _emptyPanel.Visibility = Visibility.Collapsed;
        BuildChips(rows);
        ApplyView();
        _grid.SelectedIndex = 0;
        SetStatus("");
    }

    private static string PeriodText(int days) => days >= 365 ? "12 meses" : $"{days} dias";

    private void BuildChips(List<SvnCommitRow> rows)
    {
        _chips.Children.Clear();
        var counts = SvnQuery.VersionCounts(rows);
        foreach (var (version, count) in counts.Take(10))
        {
            var v = version;
            var chip = new Button { Content = $"{version} · {count}", Height = 26, MinHeight = 0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 4), FontSize = 12,
                ToolTip = "Mostrar só os commits desta versão (clique de novo para ver todos)" };
            System.Windows.Automation.AutomationProperties.SetName(chip, $"Filtrar versão {version}: {count} commits");
            chip.Click += (_, _) => { _versionFilter = _versionFilter == v ? null : v; ApplyView(); };
            chip.Tag = v;
            _chips.Children.Add(chip);
        }
        if (counts.Count > 10)
        {
            var more = new TextBlock { Text = $"+{counts.Count - 10} versões", VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Margin = new Thickness(2, 0, 0, 4) };
            more.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            _chips.Children.Add(more);
        }
        _summaryBox.Visibility = Visibility.Visible;
    }

    private void ApplyView()
    {
        var keep = (_grid.SelectedItem as SvnCommitRow)?.Revision;
        _view = new ListCollectionView(_rows);
        if (_versionFilter is { } vf) _view.Filter = o => o is SvnCommitRow r && r.VersionList.Contains(vf);
        _grid.ItemsSource = _view;
        if (keep is { } rev) _grid.SelectedItem = _rows.FirstOrDefault(r => r.Revision == rev && (_versionFilter is null || r.VersionList.Contains(_versionFilter)));
        var shown = _view.Count;
        _summary.Text = _versionFilter is null
            ? $"{_rows.Count:N0} commit{(_rows.Count == 1 ? "" : "s")}"
            : $"{shown:N0} de {_rows.Count:N0} commits · versão {_versionFilter}";
        foreach (var c in _chips.Children.OfType<Button>())
        {
            var on = (string?)c.Tag == _versionFilter;
            if (on) c.SetResourceReference(StyleProperty, "PrimaryButton"); else c.ClearValue(StyleProperty);
        }
    }

    private SvnCommitRow? Current => _grid.SelectedItem as SvnCommitRow;

    private void OnSelected()
    {
        var row = Current;
        _copyRev.IsEnabled = _copyMsg.IsEnabled = row is not null;
        _jenkins.IsEnabled = row is { VersionList.Count: > 0 };
        _jenkins.ToolTip = row is null ? "Selecione um commit na tabela"
            : row.VersionList.Count == 0 ? "Este commit não está numa versão reconhecida" : "Abre a página do job da versão no Jenkins";
        _copyRev.ToolTip = row is null ? "Selecione um commit na tabela" : "Copia o número da revisão (duplo clique ou Ctrl+C)";
        _copyMsg.ToolTip = row is null ? "Selecione um commit na tabela" : "Copia a mensagem completa do commit";
        if (row is null)
        {
            _detailTitle.Text = "Selecione um commit";
            _detailMeta.Text = "";
            _message.Text = "";
            _files.Text = "";
            _filesLabel.Text = "Arquivos alterados";
            return;
        }
        _detailTitle.Text = $"r{row.Revision} · {row.MessageFirstLine}";
        _detailMeta.Text = $"{row.Author} · {row.TimestampText}" + (row.Versions.Length > 0 ? $" · {row.Versions}" : " · sem versão reconhecida");
        _message.Text = row.Message;
        var n = row.Paths?.Count ?? 0;
        _filesLabel.Text = n > 0 ? $"Arquivos alterados ({n:N0})" : "Arquivos alterados";
        _files.Text = n > 0 ? row.FilesText : "A consulta não trouxe a lista de arquivos deste commit.";
    }

    private void CopyRevision()
    {
        if (Current is not { } row) return;
        try
        {
            Clipboard.SetText(row.Revision.ToString());
            SetStatus($"Revisão {row.Revision} copiada.");
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            SetStatus("Não foi possível acessar a área de transferência. Tente de novo.");
        }
    }

    private void CopyMessage()
    {
        if (Current is not { } row) return;
        try
        {
            Clipboard.SetText(row.Message);
            SetStatus($"Mensagem da revisão {row.Revision} copiada.");
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            SetStatus("Não foi possível acessar a área de transferência. Tente de novo.");
        }
    }

    /// <summary>Abre a pagina do job da versao no Jenkins; com mais de uma versao no commit, abre um menu para escolher.</summary>
    private void OpenJenkins()
    {
        if (Current is not { VersionList: { Count: > 0 } versions }) return;
        if (versions.Count == 1) { OpenVersion(versions[0]); return; }
        var menu = new ContextMenu { PlacementTarget = _jenkins, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var v in versions)
        {
            var version = v;
            var item = new MenuItem { Header = $"Abrir {v}" };
            item.Click += (_, _) => OpenVersion(version);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void OpenVersion(string version)
    {
        var url = JenkinsClient.BuildUrl(_settings.JenkinsUrl, version, null);
        if (url is null) { SetStatus("A URL raiz do Jenkins não é um endereço http/https válido. Confira na aba Configurações."); return; }
        try
        {
            Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
            AppLog.Info($"Aberto no navegador: {url.AbsoluteUri}");
            SetStatus($"Aberto no navegador: {version}.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppLog.Warn($"Nao foi possivel abrir {url.AbsoluteUri} no navegador.", ex);
            SetStatus("Não foi possível abrir o navegador: " + ex.Message);
        }
    }
}
