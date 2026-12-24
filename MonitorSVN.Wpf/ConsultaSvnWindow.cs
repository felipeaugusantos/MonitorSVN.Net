using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MonitorSVN.Models;
using MonitorSVN.Services;
using static MonitorSVN.UiKit;

namespace MonitorSVN;

/// <summary>
/// Consulta SVN: procura commits no SVN, ao vivo, nos diretorios configurados. Por numero da revisao ou por texto
/// (mensagem, autor, caminho), e mostra revisao, data, autor, versao e mensagem.
/// </summary>
public sealed class ConsultaSvnWindow : Window
{
    private static readonly (string Text, int Days)[] Periods =
        { ("Últimos 7 dias", 7), ("Últimos 30 dias", 30), ("Últimos 90 dias", 90), ("Últimos 180 dias", 180), ("Último ano", 365) };

    private readonly AppSettings _settings;
    private readonly TextBox _query = new() { Height = 32, VerticalContentAlignment = VerticalAlignment.Center,
        ToolTip = "Número da revisão (507109 ou r507109) ou um texto: procura na mensagem do commit, no autor e nos caminhos. Vazio = os commits mais novos." };
    private readonly ComboBox _period = new() { Width = 150, Height = 32 };
    private readonly Button _search = new() { Content = "Consultar", Width = 110, Height = 32, IsDefault = true, Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _copy = new() { Content = "Copiar revisão", Height = 34, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), IsEnabled = false };
    private readonly DataGrid _grid = ResumoWindow.NewGrid(double.PositiveInfinity);
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private CancellationTokenSource? _cts;

    public ConsultaSvnWindow(Window owner, AppSettings settings)
    {
        _settings = settings;
        UiKit.StyleTool(this, "Consulta SVN", 1100, 640, 800, 420);

        foreach (var p in Periods) _period.Items.Add(p.Text);
        _period.SelectedIndex = 1;
        _period.ToolTip = "Até onde olhar para trás na busca por texto e na lista dos mais novos. Não vale para o número da revisão.";

        ResumoWindow.AddColumn(_grid, "Revisão", nameof(SvnCommitRow.Revision), 90);
        ResumoWindow.AddColumn(_grid, "Data", nameof(SvnCommitRow.TimestampText), 130);
        ResumoWindow.AddColumn(_grid, "Autor", nameof(SvnCommitRow.Author), 150);
        ResumoWindow.AddColumn(_grid, "Versão", nameof(SvnCommitRow.Versions), 200);
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = "Mensagem", Binding = new System.Windows.Data.Binding(nameof(SvnCommitRow.MessageFirstLine)), Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            ElementStyle = TooltipStyle()
        });
        _grid.VerticalAlignment = VerticalAlignment.Stretch;
        _grid.SelectionChanged += (_, _) => _copy.IsEnabled = _grid.SelectedItem is SvnCommitRow;
        _grid.MouseDoubleClick += (_, _) => CopySelected();
        _copy.Click += (_, _) => CopySelected();
        _search.SetResourceReference(StyleProperty, "PrimaryButton");
        _search.Click += async (_, _) => await SearchAsync();
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

        var close = CloseButton(this);
        close.HorizontalAlignment = HorizontalAlignment.Left;   // fica ao lado dos outros botoes (StackPanel)
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(_copy);
        buttons.Children.Add(close);

        var bar = new Grid();
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_period, 1);
        _period.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(_search, 2);
        bar.Children.Add(_query);
        bar.Children.Add(_period);
        bar.Children.Add(_search);

        var label = new TextBlock { Text = "Revisão ou texto", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

        var root = new Grid { Margin = new Thickness(20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(bar, 1);
        Grid.SetRow(_grid, 2);
        _grid.Margin = new Thickness(0, 12, 0, 0);
        Grid.SetRow(_status, 3);
        Grid.SetRow(buttons, 4);
        root.Children.Add(label);
        root.Children.Add(bar);
        root.Children.Add(_grid);
        root.Children.Add(_status);
        root.Children.Add(buttons);
        // cabecalho padrao no topo; o restante ocupa o espaco que sobra
        var page = new DockPanel { LastChildFill = true };
        var head = Header("Consulta SVN", "Procura commits nos diretórios monitorados, ao vivo, por revisão ou por texto.");
        head.Margin = new Thickness(20, 20, 20, 0);
        DockPanel.SetDock(head, Dock.Top);
        page.Children.Add(head);
        page.Children.Add(root);
        Content = page;

        _query.KeyDown += (_, e) => { if (e.Key == Key.Enter) e.Handled = true; };   // Enter e tratado pelo botao padrao
        Loaded += (_, _) => { _query.Focus(); SetStatus("Digite um número de revisão ou um texto e clique em Consultar, ou deixe vazio para ver os commits mais novos."); };
        Closed += (_, _) => _cts?.Cancel();
    }

    private static Style TooltipStyle()
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new System.Windows.Data.Binding(nameof(SvnCommitRow.Message))));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        return style;
    }

    private void SetStatus(string text) => _status.Text = text;

    private bool _busy;

    private async Task SearchAsync()
    {
        if (_busy) { _cts?.Cancel(); return; }   // enquanto consulta, o botao vira Cancelar
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _busy = true;

        var text = _query.Text.Trim();
        var days = Periods[Math.Max(0, _period.SelectedIndex)].Days;
        _search.Content = "Cancelar";
        _grid.ItemsSource = null;
        SetStatus("Consultando o SVN…");
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var result = await SvnQuery.RunAsync(new SvnClient(_settings.SvnExecutable), _settings, text, days, SvnQuery.DefaultLimit, ct);
            _grid.ItemsSource = result.Rows;
            var summary = result.Rows.Count switch
            {
                0 => SvnQuery.TryParseRevision(text, out var r) ? $"A revisão {r} não alterou nenhum dos diretórios monitorados." : "Nenhum commit encontrado.",
                1 => "1 commit.",
                var n => n >= SvnQuery.DefaultLimit ? $"{n} commits (mostrando só os {SvnQuery.DefaultLimit} mais novos; afine a busca)." : $"{n} commits."
            };
            if (result.Problems.Count > 0)
                summary += Environment.NewLine + "Falhou em: " + string.Join(" | ", result.Problems);
            SetStatus(summary);
            AppLog.Info($"Consulta SVN: '{text}' ({days} dias) -> {result.Rows.Count} commit(s), {result.Problems.Count} problema(s).");
        }
        catch (OperationCanceledException) { if (IsLoaded) SetStatus("Consulta cancelada."); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Xml.XmlException)
        {
            AppLog.Warn("Consulta SVN falhou.", ex);
            SetStatus("Não foi possível consultar o SVN: " + ex.Message);
        }
        finally
        {
            Mouse.OverrideCursor = null;
            _busy = false;
            _search.Content = "Consultar";
        }
    }

    private void CopySelected()
    {
        if (_grid.SelectedItem is not SvnCommitRow row) return;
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
}
