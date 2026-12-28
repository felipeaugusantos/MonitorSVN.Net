using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using MonitorSVN.Models;
using MonitorSVN.Services;

namespace MonitorSVN;

/// <summary>
/// Resumo gerencial do historico: indicadores, commits por dia, tabelas por dia e por autor e a secao Releases.
/// Tudo com as cores do tema (claro/escuro); a cor nunca e a unica informacao (ha sempre texto e numero).
/// </summary>
public sealed class ResumoWindow : Window
{
    private static readonly (string Text, int Days)[] Periods =
        { ("Hoje", 1), ("7 dias", 7), ("30 dias", 30), ("90 dias", 90) };

    private const double ChartHeight = 96;

    private readonly IEnumerable<LogEntry> _entries;
    private readonly Func<CancellationToken, Task<IReadOnlyList<string>>>? _listJobs;
    private readonly CancellationTokenSource _cts = new();
    private IReadOnlyList<string>? _jobs;
    private bool _jobsLoaded;
    private int _selected = 1;

    private readonly List<Button> _periodButtons = new();
    private readonly (string Label, string Accent)[] _cardSpecs =
    {
        ("Commits", "NeutralBrush"), ("Gerados", "SuccessBrush"), ("Erros", "DangerBrush"),
        ("Em andamento", "PrimaryBrush"), ("Tempo médio de geração", "NeutralBrush"), ("Commit até pronto", "NeutralBrush")
    };
    private readonly List<(TextBlock Value, TextBlock Sub, Border Card)> _cards = new();

    private readonly StackPanel _content = new();
    private readonly TextBlock _empty = new()
    {
        TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 24, 0, 8), Visibility = Visibility.Collapsed,
        Text = "Nenhum commit registrado neste período.\n\nO histórico é gravado neste computador, a cada verificação " +
               "do app. Em uma máquina nova ou recém-instalada ele começa vazio e vai enchendo com o uso."
    };
    private readonly StackPanel _chartSection = new();
    private readonly System.Windows.Controls.Primitives.UniformGrid _chart = new() { Rows = 1, Height = ChartHeight, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Grid _chartAxis = new() { Margin = new Thickness(0, 4, 0, 0) };
    private readonly Border _legendHost = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly DataGrid _dayGrid = NewGrid(260);
    private readonly DataGrid _authorGrid = NewGrid(260);
    private readonly DataGrid _releases = NewGrid(300);
    private readonly TextBlock _releaseNote = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 0, 0, 8) };
    private readonly StackPanel _releaseSection = new();
    private readonly TextBlock _note = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 8, 0, 0) };
    private ScrollViewer _scroll = null!;

    public ResumoWindow(Window owner, IEnumerable<LogEntry> entries, Func<CancellationToken, Task<IReadOnlyList<string>>>? listJobs = null)
    {
        _entries = entries;
        _listJobs = listJobs;
        Closed += (_, _) => _cts.Cancel();

        UiKit.StyleDialog(this, owner, "Resumo", 940);
        // janela maior, com rolagem e redimensionavel (StyleDialog e para janelas pequenas, de altura pelo conteudo)
        var work = SystemParameters.WorkArea;
        Width = Math.Min(940, work.Width - 40);
        Height = Math.Min(780, work.Height - 40);
        MinWidth = Math.Min(760, Width);
        MinHeight = Math.Min(480, Height);
        SizeToContent = SizeToContent.Manual;
        ResizeMode = ResizeMode.CanResize;

        // ---- tabelas
        AddNumber(_dayGrid, "Dia", nameof(DayStat.DayText), 150, right: false);
        AddNumber(_dayGrid, "Commits", nameof(DayStat.Commits), 70);
        AddNumber(_dayGrid, "Gerados", nameof(DayStat.Generated), 70);
        AddNumber(_dayGrid, "Erros", nameof(DayStat.Errors), 60);
        AddNumber(_dayGrid, "Tempo médio", nameof(DayStat.AvgText), 100);

        AddNumber(_authorGrid, "Autor", nameof(AuthorStat.Author), 170, right: false);
        AddNumber(_authorGrid, "Commits", nameof(AuthorStat.Commits), 70);
        AddNumber(_authorGrid, "Com erro", nameof(AuthorStat.Errors), 70);
        _authorGrid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Taxa de erro", Width = 130, SortMemberPath = nameof(AuthorStat.RateValue),
            CellTemplate = Template(@"<StackPanel Orientation=""Horizontal"" VerticalAlignment=""Center"">
  <ProgressBar Minimum=""0"" Maximum=""1"" Value=""{Binding RateValue, Mode=OneWay}"" Width=""60"" Height=""6"" BorderThickness=""0""
               Foreground=""{DynamicResource DangerBrush}"" Background=""{DynamicResource BorderBrush}""/>
  <TextBlock Text=""{Binding RateText}"" Margin=""8,0,0,0"" MinWidth=""34"" TextAlignment=""Right""/>
</StackPanel>")
        });

        _releases.RowHeight = double.NaN;
        _releases.MinRowHeight = 32;
        AddNumber(_releases, "Versão", nameof(ReleaseRow.Group), 190, right: false);
        AddNumber(_releases, "Última", nameof(ReleaseRow.Latest), 210, right: false);
        AddNumber(_releases, "Geradas", nameof(ReleaseRow.Releases), 70);
        _releases.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Situação", Width = 130, SortMemberPath = nameof(ReleaseRow.HasLatest),
            CellTemplate = Template(@"<Border CornerRadius=""9"" Padding=""8,2"" HorizontalAlignment=""Left"" VerticalAlignment=""Center"">
  <Border.Style><Style TargetType=""Border"">
    <Setter Property=""Background"" Value=""{DynamicResource WarningSoftBrush}""/>
    <Style.Triggers><DataTrigger Binding=""{Binding HasLatest}"" Value=""True""><Setter Property=""Background"" Value=""{DynamicResource SuccessSoftBrush}""/></DataTrigger></Style.Triggers>
  </Style></Border.Style>
  <TextBlock Text=""{Binding StateText}"" FontSize=""11.5"" FontWeight=""SemiBold"">
    <TextBlock.Style><Style TargetType=""TextBlock"">
      <Setter Property=""Foreground"" Value=""{DynamicResource WarningBrush}""/>
      <Style.Triggers><DataTrigger Binding=""{Binding HasLatest}"" Value=""True""><Setter Property=""Foreground"" Value=""{DynamicResource SuccessBrush}""/></DataTrigger></Style.Triggers>
    </Style></TextBlock.Style>
  </TextBlock>
</Border>")
        });
        _releases.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Destino", Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 220, SortMemberPath = nameof(ReleaseRow.Where),
            CellTemplate = Template(@"<TextBlock Text=""{Binding Where}"" TextWrapping=""Wrap"" FontSize=""12"" Margin=""0,5"" VerticalAlignment=""Center""/>")
        });

        // ---- topo fixo: titulo, periodo
        var header = UiKit.Header("Resumo", "Como estão as gerações de versão no período: totais, erros, tempos e releases.");
        var period = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        AutomationProperties.SetName(period, "Período do resumo");
        for (var i = 0; i < Periods.Length; i++)
        {
            var index = i;
            var b = new Button { Content = Periods[i].Text, MinWidth = 86, Height = 32, Margin = new Thickness(0, 0, 8, 0) };
            AutomationProperties.SetName(b, "Período: " + Periods[i].Text);
            b.Click += (_, _) => SelectPeriod(index);
            _periodButtons.Add(b);
            period.Children.Add(b);
        }

        // ---- indicadores
        var cards = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Columns = _cardSpecs.Length, Margin = new Thickness(0, 0, -8, 12) };
        foreach (var (label, accent) in _cardSpecs) cards.Children.Add(NewCard(label, accent));

        // ---- grafico
        _chartSection.Children.Add(UiKit.FieldLabel("Commits por dia"));
        _chartSection.Children.Add(_chart);
        _chartSection.Children.Add(_chartAxis);
        _chartSection.Children.Add(_legendHost);
        var chartCard = UiKit.Card(_chartSection, new Thickness(0, 0, 0, 12));

        // ---- por dia | por autor, lado a lado
        var dayPanel = new StackPanel();
        dayPanel.Children.Add(UiKit.FieldLabel("Por dia"));
        dayPanel.Children.Add(_dayGrid);
        var authorPanel = new StackPanel();
        authorPanel.Children.Add(UiKit.FieldLabel("Por autor (clique no título da coluna para ordenar)"));
        authorPanel.Children.Add(_authorGrid);
        var two = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        two.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 330 });
        two.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        two.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 330 });
        var dayCard = UiKit.Card(dayPanel, new Thickness(0));
        var authorCard = UiKit.Card(authorPanel, new Thickness(0));
        UiKit.Place(two, dayCard, 0, 0);
        UiKit.Place(two, authorCard, 2, 0);

        // ---- releases
        _releaseSection.Children.Add(UiKit.FieldLabel("Releases: a última de cada versão vai para VERSOES; as anteriores, para _VERSOES_INDIVIDUAIS"));
        _releaseNote.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _releaseSection.Children.Add(_releaseNote);
        _releaseSection.Children.Add(_releases);
        var releaseCard = UiKit.Card(_releaseSection, new Thickness(0, 0, 0, 0));

        _content.Children.Add(cards);
        _content.Children.Add(chartCard);
        _content.Children.Add(two);
        _content.Children.Add(releaseCard);
        _note.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        _empty.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

        var body = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        body.Children.Add(_empty);
        body.Children.Add(_content);
        body.Children.Add(_note);
        _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body, Focusable = false };

        // ---- rodape fixo
        var close = new Button { Content = "Fechar", Width = 90, Height = 34, IsCancel = true };
        var export = new Button { Content = "Exportar CSV…", Padding = new Thickness(16, 0, 16, 0), Height = 34, Margin = new Thickness(0, 0, 8, 0),
                                  ToolTip = "Salva os commits do período (com início, término, duração e status) para abrir no Excel" };
        export.Click += (_, _) => Export();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(export);
        buttons.Children.Add(close);

        var top = new StackPanel();
        top.Children.Add(header);
        top.Children.Add(period);

        var root = new DockPanel { Margin = new Thickness(24, 20, 24, 20) };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(top);
        root.Children.Add(buttons);
        root.Children.Add(_scroll);
        Content = root;

        foreach (var g in new[] { _dayGrid, _authorGrid, _releases }) ForwardWheel(g);
        AutomationProperties.SetName(_dayGrid, "Commits por dia");
        AutomationProperties.SetName(_authorGrid, "Commits por autor");
        AutomationProperties.SetName(_releases, "Releases por versão");

        UpdatePeriodButtons();
        Refresh();
        Loaded += async (_, _) => await LoadJobsAsync();
    }

    // ------------------------------------------------------------ pecas de interface

    private static DataTemplate Template(string inner) =>
        (DataTemplate)XamlReader.Parse(
            @"<DataTemplate xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation"" xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml"">" + inner + "</DataTemplate>");

    private UIElement NewCard(string label, string accent)
    {
        var accentBar = new Border { Width = 4 };
        accentBar.SetResourceReference(Border.BackgroundProperty, accent);
        var l = new TextBlock { Text = label, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        l.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var value = new TextBlock { FontSize = 24, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 0) };
        value.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var sub = new TextBlock { FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        sub.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        var text = new StackPanel { Margin = new Thickness(10, 8, 8, 8) };
        text.Children.Add(l);
        text.Children.Add(value);
        text.Children.Add(sub);
        var inner = new DockPanel();
        DockPanel.SetDock(accentBar, Dock.Left);
        inner.Children.Add(accentBar);
        inner.Children.Add(text);
        var card = new Border { Child = inner, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 8, 0), ClipToBounds = true };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        _cards.Add((value, sub, card));
        return card;
    }

    private void SetCard(int index, string value, string sub)
    {
        var (v, s, card) = _cards[index];
        v.Text = value;
        s.Text = sub;
        AutomationProperties.SetName(card, $"{_cardSpecs[index].Label}: {value}. {sub}");
    }

    private void SelectPeriod(int index)
    {
        if (index == _selected) return;
        _selected = index;
        UpdatePeriodButtons();
        Refresh();
    }

    private void UpdatePeriodButtons()
    {
        for (var i = 0; i < _periodButtons.Count; i++)
        {
            var b = _periodButtons[i];
            if (i == _selected) b.SetResourceReference(StyleProperty, "PrimaryButton");
            else b.ClearValue(StyleProperty);
            b.FontWeight = i == _selected ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private int SelectedDays => Periods[Math.Max(0, _selected)].Days;

    /// <summary>Coluna de texto; numeros alinhados a direita (cabecalho junto).</summary>
    private static void AddNumber(DataGrid grid, string header, string path, double width, bool right = true)
    {
        var col = new DataGridTextColumn { Header = header, Binding = new System.Windows.Data.Binding(path), Width = width };
        if (right)
        {
            var cell = new Style(typeof(TextBlock));
            cell.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            cell.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right));
            col.ElementStyle = cell;
            var head = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader), grid.ColumnHeaderStyle);
            head.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Right));
            col.HeaderStyle = head;
        }
        grid.Columns.Add(col);
    }

    /// <summary>A roda do mouse sobre uma tabela que ja chegou ao fim rola a janela, em vez de ficar presa na tabela.</summary>
    private void ForwardWheel(DataGrid grid) =>
        grid.PreviewMouseWheel += (_, e) =>
        {
            var inner = FindScrollViewer(grid);
            var atTop = inner is null || inner.VerticalOffset <= 0;
            var atBottom = inner is null || inner.VerticalOffset >= inner.ScrollableHeight;
            if (inner is null || inner.ScrollableHeight <= 0 || (e.Delta > 0 && atTop) || (e.Delta < 0 && atBottom))
            {
                e.Handled = true;
                _scroll.ScrollToVerticalOffset(_scroll.VerticalOffset - e.Delta);
            }
        };

    private static ScrollViewer? FindScrollViewer(DependencyObject d)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var child = VisualTreeHelper.GetChild(d, i);
            if (child is ScrollViewer sv) return sv;
            if (FindScrollViewer(child) is { } found) return found;
        }
        return null;
    }

    internal static DataGrid NewGrid(double height)
    {
        var grid = new DataGrid
        {
            MaxHeight = height, IsReadOnly = true, AutoGenerateColumns = false, HeadersVisibility = DataGridHeadersVisibility.Column,
            CanUserAddRows = false, CanUserResizeRows = false, SelectionMode = DataGridSelectionMode.Single,
            SelectionUnit = DataGridSelectionUnit.FullRow, GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            RowHeight = 30, BorderThickness = new Thickness(0, 1, 0, 0), VerticalGridLinesBrush = Brushes.Transparent,
            Background = Brushes.Transparent, RowBackground = Brushes.Transparent,
            AlternatingRowBackground = Brushes.Transparent
        };
        grid.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        grid.SetResourceReference(Control.BorderBrushProperty, "BorderBrush");
        grid.SetResourceReference(DataGrid.HorizontalGridLinesBrushProperty, "BorderBrush");

        var header = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
        header.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        header.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("TextMutedBrush")));
        header.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        header.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 6, 8, 6)));
        grid.ColumnHeaderStyle = header;

        var cell = new Style(typeof(DataGridCell));
        cell.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        cell.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        cell.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8, 0, 8, 0)));
        cell.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center));
        var selected = new Trigger { Property = DataGridCell.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.ForegroundProperty, new DynamicResourceExtension("SelectionTextBrush")));
        cell.Triggers.Add(selected);
        grid.CellStyle = cell;

        var row = new Style(typeof(DataGridRow));
        row.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("HoverBrush")));
        row.Triggers.Add(hover);
        var rowSel = new Trigger { Property = DataGridRow.IsSelectedProperty, Value = true };
        rowSel.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("SelectionBrush")));
        row.Triggers.Add(rowSel);
        grid.RowStyle = row;
        return grid;
    }

    internal static void AddColumn(DataGrid grid, string header, string path, double width) =>
        grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new System.Windows.Data.Binding(path), Width = width });

    // ------------------------------------------------------------ grafico

    private static StackPanel Legend(Summary s)
    {
        var others = Math.Max(0, s.Commits - s.Generated - s.Errors);
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (text, count, brush) in new[] { ("Gerados", s.Generated, "SuccessBrush"), ("Erros", s.Errors, "DangerBrush"), ("Outros", others, "BorderStrongBrush") })
        {
            var dot = new System.Windows.Shapes.Rectangle { Width = 10, Height = 10, RadiusX = 2, RadiusY = 2, Margin = new Thickness(0, 0, 5, 0) };
            dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brush);
            var label = new TextBlock { Text = $"{text} {count}", FontSize = 12, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            panel.Children.Add(dot);
            panel.Children.Add(label);
        }
        return panel;
    }

    /// <summary>Barras empilhadas por dia (todos os dias do periodo, inclusive os sem commit); o dia de hoje fica com o fundo destacado.</summary>
    private void DrawChart(Summary s, int days)
    {
        _chart.Children.Clear();
        _chartAxis.Children.Clear();
        _chartAxis.ColumnDefinitions.Clear();
        _chartSection.Parent?.SetValue(UIElement.VisibilityProperty, days <= 1 ? Visibility.Collapsed : Visibility.Visible);   // 1 dia so: a tabela basta
        _legendHost.Child = Legend(s);
        if (days <= 1) return;

        AutomationProperties.SetName(_chart,
            $"Commits por dia de {s.From:dd/MM} a {s.From.AddDays(days - 1):dd/MM}: {s.Commits} commits, {s.Generated} gerados, {s.Errors} com erro.");

        var byDay = s.ByDay.ToDictionary(d => d.Day);
        var max = Math.Max(1, s.ByDay.Select(d => d.Commits).DefaultIfEmpty(0).Max());
        for (var i = 0; i < days; i++)
        {
            var day = s.From.AddDays(i);
            byDay.TryGetValue(day, out var stat);
            var commits = stat?.Commits ?? 0;
            var generated = stat?.Generated ?? 0;
            var errors = stat?.Errors ?? 0;
            var others = commits - generated - errors;

            var column = new Grid
            {
                Margin = new Thickness(days > 30 ? 0.5 : 2, 0, days > 30 ? 0.5 : 2, 0), Background = Brushes.Transparent,
                ToolTip = $"{day:dd/MM/yyyy (ddd)}{(day == DateTime.Today ? " - hoje" : "")}\n{commits} commit(s): {generated} gerado(s), {errors} com erro, {others} outro(s)"
            };
            if (day == DateTime.Today) column.SetResourceReference(Panel.BackgroundProperty, "HoverBrush");
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
            // de cima para baixo: Outros, Erros, Gerados (os gerados ficam na base)
            foreach (var (count, brush) in new[] { (others, "BorderStrongBrush"), (errors, "DangerBrush"), (generated, "SuccessBrush") })
            {
                if (count <= 0) continue;
                var bar = new System.Windows.Shapes.Rectangle { Height = Math.Max(2, (ChartHeight - 2) * count / max), RadiusX = 1, RadiusY = 1 };
                bar.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brush);
                stack.Children.Add(bar);
            }
            if (commits == 0)   // dia sem commit: marca fina na base, para a escala continuar legivel
            {
                var tick = new System.Windows.Shapes.Rectangle { Height = 1 };
                tick.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "BorderStrongBrush");
                stack.Children.Add(tick);
            }
            column.Children.Add(stack);
            _chart.Children.Add(column);
        }

        // eixo: primeiro e ultimo dia
        _chartAxis.ColumnDefinitions.Add(new ColumnDefinition());
        _chartAxis.ColumnDefinitions.Add(new ColumnDefinition());
        void Axis(string text, int col, HorizontalAlignment align)
        {
            var t = new TextBlock { Text = text, FontSize = 11, HorizontalAlignment = align };
            t.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            Grid.SetColumn(t, col);
            _chartAxis.Children.Add(t);
        }
        Axis(s.From.ToString("dd/MM"), 0, HorizontalAlignment.Left);
        Axis($"{s.From.AddDays(days - 1):dd/MM}   (máx. {max}/dia)", 1, HorizontalAlignment.Right);
    }

    // ------------------------------------------------------------ dados

    private void Export()
    {
        var days = SelectedDays;
        var csv = CsvExporter.Build(_entries, DateTime.Now, days);
        var rows = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length - 1;
        if (rows == 0)
        {
            MessageDialog.Info(this, "Exportar CSV", "Não há commits no período escolhido.");
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Exportar CSV",
            Filter = "CSV (*.csv)|*.csv",
            FileName = $"MonitorSVN-{DateTime.Now:yyyyMMdd}-{days}d.csv",
            DefaultExt = ".csv",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            CsvExporter.Save(dialog.FileName, csv);
            AppLog.Info($"CSV exportado: {dialog.FileName} ({rows} linhas).");
            MessageDialog.Info(this, "Exportar CSV", $"{rows} linha(s) salvas em:\n{dialog.FileName}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn("Nao foi possivel exportar o CSV.", ex);
            MessageDialog.Info(this, "Não foi possível salvar", ex.Message + "\n\nSe o arquivo estiver aberto no Excel, feche-o e tente de novo.");
        }
    }

    /// <summary>Consulta os jobs do Jenkins (so leitura, ate 15 s) e refaz a secao Releases; sem Jenkins, ela usa so o que foi gerado.</summary>
    private async Task LoadJobsAsync()
    {
        if (_listJobs is not null)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                _jobs = await _listJobs(timeout.Token);
            }
            catch (OperationCanceledException) when (_cts.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or OperationCanceledException or UriFormatException
                                          or System.Text.Json.JsonException or ArgumentException)
            {
                AppLog.Warn("Resumo: nao foi possivel consultar a ultima release no Jenkins.", ex);
            }
        }
        _jobsLoaded = true;
        Refresh();
    }

    private void RefreshReleases(int days)
    {
        var from = DateTime.Now.Date.AddDays(-(days - 1));
        var inPeriod = _entries.Where(e => e.Timestamp.Date >= from).ToList();
        var r = ReleaseSummary.Calculate(inPeriod, _jobs);
        _releaseSection.Parent?.SetValue(UIElement.VisibilityProperty, r.Versions == 0 && r.Unknown == 0 ? Visibility.Collapsed : Visibility.Visible);
        _releases.ItemsSource = r.Rows;
        _releases.Visibility = r.Rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        var source = !_jobsLoaded && _listJobs is not null ? "Consultando o Jenkins para saber a última release…"
            : r.FromJenkins ? "" : "Jenkins indisponível ou não configurado: a última release foi estimada só pelo que foi gerado no período.";
        _releaseNote.Text = $"{r.LatestCount} versão(ões) com a última release gerada, {r.OlderCount} release(s) anterior(es)" +
                            (r.Unknown > 0 ? $", {r.Unknown} sem número de build no nome (fora da regra)" : "") + "." +
                            (source.Length > 0 ? "\n" + source : "");
    }

    private void Refresh()
    {
        var days = SelectedDays;
        var s = SummaryCalculator.Calculate(_entries, DateTime.Now, days);

        _empty.Visibility = s.Commits == 0 ? Visibility.Visible : Visibility.Collapsed;
        _content.Visibility = s.Commits == 0 ? Visibility.Collapsed : Visibility.Visible;

        SetCard(0, s.Commits.ToString(), $"{s.ByDay.Count} dia(s) com commit");
        SetCard(1, s.Generated.ToString(), s.Commits > 0 ? $"{(double)s.Generated / s.Commits:P0} dos commits" : "");
        SetCard(2, s.Errors.ToString(), s.ErrorRate is { } r ? $"Taxa de erro {r:P0} ({s.Errors} de {s.Generated + s.Errors} gerações terminadas)" : "Nenhuma geração terminada");
        SetCard(3, s.InProgress.ToString(), $"{s.Pending} pendente(s), {s.Ignored} ignorado(s)");
        SetCard(4, SummaryCalculator.Format(s.AvgBuild), s.BuildsMeasured > 0 ? $"maior {SummaryCalculator.Format(s.MaxBuild)}, {s.BuildsMeasured} medida(s)" : "sem medidas no período");
        SetCard(5, SummaryCalculator.Format(s.AvgCommitToReady), "tempo médio do commit à versão pronta");

        DrawChart(s, days);
        _dayGrid.ItemsSource = s.ByDay;
        _authorGrid.ItemsSource = s.ByAuthor;
        RefreshReleases(days);
        _note.Text = "O histórico é guardado por " + MonitorService.HistoryDays + " dias. Tempos só existem para versões " +
                     "disparadas depois de o app passar a gravar Início e Término; as antigas ficam de fora das médias.";
    }
}
