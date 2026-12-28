using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DdlCore = global::DdlMonitor;
using MonitorSVN.Models;
using MonitorSVN.Services;
using static MonitorSVN.UiKit;

namespace MonitorSVN;

/// <summary>
/// Conferência de DDL: explica, só lendo, o que o monitor faz com um requisito (commits, DDL, banco, pendências) e permite
/// ignorar um requisito (ou só uma pasta de versão) quando o aviso é falso. Ignorar só mexe no estado do monitor, nunca nos bancos.
/// </summary>
public sealed class DdlWindow : Window
{
    private const string AllFolders = "Todas as pastas";

    private readonly AppSettings _settings;
    private readonly string _dataFolder;
    private readonly TextBox _req = new() { Width = 120, Height = 32, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Número do requisito (Req.)" };
    private readonly ComboBox _folder = new() { Height = 32, IsEditable = true, MinWidth = 260 };
    private readonly TextBox _note = new() { Height = 32, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Motivo (opcional), só para lembrar depois" };
    private readonly Button _explain = new() { Content = "Explicar", Width = 100, Height = 32, IsDefault = true, Margin = new Thickness(8, 0, 0, 0) };
    private readonly Button _generate = new() { Content = "Gerar script", Width = 110, Height = 32, Margin = new Thickness(8, 0, 0, 0),
        ToolTip = "Gera o arquivo .sql dos comandos pendentes do requisito (por banco). Só lê; não executa nada." };
    private readonly Button _generateAll = new() { Content = "Gerar todos pendentes", Width = 160, Height = 32, Margin = new Thickness(8, 0, 0, 0),
        ToolTip = "Gera de uma vez o script de todos os requisitos ainda não aplicados (um .sql por banco, na ordem do commit). Só lê; não executa nada." };
    private readonly Button _tracking = new() { Content = "Acompanhamento", Width = 130, Height = 32, Margin = new Thickness(8, 0, 0, 0),
        ToolTip = "Lista o que ainda não foi aplicado e o que já foi aplicado" };
    private string? _lastFolder;
    private readonly Button _ignore = new() { Content = "Ignorar", Width = 100, Height = 32, Margin = new Thickness(8, 0, 0, 0) };
    private readonly TextBox _output = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, FontFamily = new System.Windows.Media.FontFamily("Consolas"),
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        Height = double.NaN, VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 12, 0, 0)
    };
    private readonly ListBox _ignored = new() { Height = 96 };
    private readonly Button _remove = new() { Content = "Voltar a conferir", Height = 32, Padding = new Thickness(14, 0, 14, 0), IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private List<DdlCore.State.IgnoreRule> _rules = [];
    private CancellationTokenSource? _cts;
    private bool _running;

    public DdlWindow(Window owner, AppSettings settings, string dataFolder)
    {
        _settings = settings;
        _dataFolder = dataFolder;
        UiKit.StyleTool(this, "Conferência de DDL", 1020, 800, 760, 520);

        _folder.Items.Add(AllFolders);
        foreach (var d in DdlWatch.FolderUrls(settings)) _folder.Items.Add(d.TrimEnd('/').Split('/').Last());
        _folder.SelectedIndex = 0;
        _folder.ToolTip = "Ignorar vale para todas as pastas ou só para a pasta de versão escolhida. Explicar sempre olha todas.";
        _explain.SetResourceReference(StyleProperty, "PrimaryButton");
        _explain.Click += async (_, _) =>
        {
            if (_running) { _cts?.Cancel(); return; }   // enquanto roda, o botao vira Cancelar
            await ExplainAsync();
        };
        _ignore.Click += async (_, _) => await IgnoreAsync();
        _generate.Click += async (_, _) => await GenerateAsync(false);
        _generateAll.Click += async (_, _) => await GenerateAsync(true);
        _tracking.Click += async (_, _) => await ShowTrackingAsync();
        _remove.Click += async (_, _) => await UnignoreAsync();
        _ignored.SelectionChanged += (_, _) => _remove.IsEnabled = _ignored.SelectedIndex >= 0;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");

        var close = CloseButton(this);

        // cabecalho
        var header = Header("Conferência de DDL", "Veja por que um requisito foi (ou não foi) avisado e ignore alarmes falsos. Somente leitura: nenhum banco é alterado.");

        // formulario em cartao: cada campo com seu rotulo
        var form = new Grid();
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        form.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        form.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _folder.Margin = new Thickness(12, 0, 0, 0);
        _note.Margin = new Thickness(12, 0, 0, 0);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 0, 0) };
        _explain.Margin = new Thickness(0);
        _ignore.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(_explain);
        buttons.Children.Add(_generate);
        buttons.Children.Add(_generateAll);
        buttons.Children.Add(_ignore);
        buttons.Children.Add(_tracking);
        var l1 = FieldLabel("Requisito"); var l2 = FieldLabel("Pasta de versão (para Ignorar)"); var l3 = FieldLabel("Motivo (opcional)");
        l2.Margin = new Thickness(12, 0, 0, 4); l3.Margin = new Thickness(12, 0, 0, 4);
        Place(form, l1, 0, 0); Place(form, l2, 1, 0); Place(form, l3, 2, 0);
        Place(form, _req, 0, 1); Place(form, _folder, 1, 1); Place(form, _note, 2, 1); Place(form, buttons, 3, 1);

        // resultado
        var outTitle = FieldLabel("Resultado da análise");
        var copy = new Button { Content = "Copiar resultado", Height = 26, MinHeight = 0, Padding = new Thickness(12, 0, 12, 0), FontSize = 12,
                                ToolTip = "Copia a análise para mandar ao suporte" };
        copy.Click += (_, _) =>
        {
            if (_output.Text.Length == 0) { SetStatus("Não há resultado para copiar. Clique em Explicar."); return; }
            try { Clipboard.SetText(_output.Text); SetStatus("Resultado copiado."); }
            catch (System.Runtime.InteropServices.COMException) { SetStatus("Não foi possível acessar a área de transferência."); }
        };
        var outHead = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        DockPanel.SetDock(copy, Dock.Right);
        outHead.Children.Add(copy);
        outTitle.Margin = new Thickness(0);
        outTitle.VerticalAlignment = VerticalAlignment.Center;
        outHead.Children.Add(outTitle);
        var outPanel = new DockPanel();
        DockPanel.SetDock(outHead, Dock.Top);
        outPanel.Children.Add(outHead);
        outPanel.Children.Add(_output);
        _output.Margin = new Thickness(0);

        // ignorados
        var ignTitle = FieldLabel("Requisitos ignorados");
        var ignPanel = new StackPanel();
        ignPanel.Children.Add(ignTitle);
        ignPanel.Children.Add(_ignored);
        ignPanel.Children.Add(_remove);

        var footer = Footer(_status, close);

        var root = new Grid { Margin = new Thickness(24, 20, 24, 20) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var formCard = Card(form, new Thickness(0, 0, 0, 12));
        var outCard = Card(outPanel, new Thickness(0, 0, 0, 12));
        var ignCard = Card(ignPanel, new Thickness(0));
        Grid.SetRow(formCard, 1);
        Grid.SetRow(outCard, 2);
        Grid.SetRow(ignCard, 3);
        Grid.SetRow(footer, 4);
        root.Children.Add(header);
        root.Children.Add(formCard);
        root.Children.Add(outCard);
        root.Children.Add(ignCard);
        root.Children.Add(footer);
        Content = root;

        _req.KeyDown += (_, e) => { if (e.Key == Key.Enter) e.Handled = true; };
        Loaded += async (_, _) => { _req.Focus(); await RefreshIgnoredAsync(); SetStatus("Digite o número do requisito e clique em Explicar. Só lê: não grava nada e não altera bancos."); };
        Closed += (_, _) => _cts?.Cancel();
    }

    /// <summary>Preenche o requisito e ja explica (usado pelos avisos da central).</summary>
    public void ExplainReq(int req)
    {
        _req.Text = req.ToString();
        Activate();
        _ = ExplainAsync();
    }

    private void SetStatus(string text) => _status.Text = text;

    private bool TryReq(out int req)
    {
        if (int.TryParse(_req.Text.Trim().Replace("Req.", "", StringComparison.OrdinalIgnoreCase).Trim(), out req) && req > 0) return true;
        SetStatus("Informe o número do requisito (só dígitos).");
        return false;
    }

    private string? FolderChoice()
    {
        var t = _folder.Text.Trim();
        return t.Length == 0 || t.Equals(AllFolders, StringComparison.OrdinalIgnoreCase) ? null : t;
    }

    private async Task ExplainAsync()
    {
        if (!TryReq(out var req)) return;
        if (!DdlWatch.IsReady(_settings)) { SetStatus("Configure o SVN e o MySQL e deixe a conferência de DDL ligada para explicar."); return; }
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _running = true;
        _explain.Content = "Cancelar";
        _output.Text = "";
        SetStatus("Consultando SVN, Diário e MySQL…");
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            _output.Text = await DdlWatch.ExplainAsync(_settings, _dataFolder, req, ct);
            SetStatus("Pronto. Se o alerta for falso, clique em Ignorar.");
        }
        catch (OperationCanceledException) { if (_cts?.Token == ct) SetStatus("Análise cancelada."); }
        catch (Exception ex)
        {
            AppLog.Warn("Explicar req falhou.", ex);
            SetStatus("Não foi possível explicar: " + ex.Message);
        }
        finally
        {
            if (_cts?.Token == ct)   // uma analise mais nova pode ter assumido o botao
            {
                Mouse.OverrideCursor = null;
                _running = false;
                _explain.Content = "Explicar";
            }
        }
    }

    private async Task GenerateAsync(bool all)
    {
        var req = 0;
        if (!all && !TryReq(out req)) return;
        if (!DdlWatch.IsReady(_settings)) { SetStatus("Configure o SVN e o MySQL e deixe a conferência de DDL ligada."); return; }
        _generate.IsEnabled = false;
        _generateAll.IsEnabled = false;
        SetStatus("Conferindo o requisito e gerando o script…");
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var (message, folder) = all
                ? await DdlWatch.GenerateAllPendingAsync(_settings, _dataFolder, CancellationToken.None)
                : await DdlWatch.GenerateScriptAsync(_settings, _dataFolder, req, CancellationToken.None);
            _output.Text = message;
            _lastFolder = folder;
            SetStatus(folder is null ? "Nada a gerar." : "Script gerado. Abrindo a pasta…");
            if (folder is not null)
            {
                AppLog.Info($"DDL: script {(all ? "de todos os pendentes" : "do req " + req)} gerado em {folder}.");
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo { FileName = folder, UseShellExecute = true }); }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { SetStatus("Script gerado em " + folder); }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Warn("Gerar script falhou.", ex);
            SetStatus("Não foi possível gerar: " + ex.Message);
        }
        finally { Mouse.OverrideCursor = null; _generate.IsEnabled = true; _generateAll.IsEnabled = true; }
    }

    private async Task ShowTrackingAsync()
    {
        try
        {
            _output.Text = DdlWatch.FormatTracking(await DdlWatch.TrackingAsync(_dataFolder, CancellationToken.None));
            SetStatus("Acompanhamento do estado guardado pelo monitor (atualiza a cada varredura).");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            SetStatus("Não foi possível ler o acompanhamento: " + ex.Message);
        }
    }

    private async Task IgnoreAsync()
    {
        if (!TryReq(out var req)) return;
        try
        {
            await DdlWatch.IgnoreAsync(_dataFolder, req, FolderChoice(), _note.Text, CancellationToken.None);
            AppLog.Info($"DDL: req {req} ignorado ({FolderChoice() ?? "todas as pastas"}).");
            SetStatus($"Req {req} ignorado ({FolderChoice() ?? "todas as pastas"}). Não será mais conferido nem avisado.");
            await RefreshIgnoredAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn("Ignorar req falhou.", ex);
            SetStatus("Não foi possível ignorar: " + ex.Message);
        }
    }

    private async Task UnignoreAsync()
    {
        if (_ignored.SelectedIndex < 0 || _ignored.SelectedIndex >= _rules.Count) return;
        var r = _rules[_ignored.SelectedIndex];
        try
        {
            await DdlWatch.UnignoreAsync(_dataFolder, r.Req, r.Folder, CancellationToken.None);
            SetStatus($"Req {r.Req} volta a ser conferido na próxima varredura.");
            await RefreshIgnoredAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn("Voltar a conferir falhou.", ex);
            SetStatus("Não foi possível alterar: " + ex.Message);
        }
    }

    private async Task RefreshIgnoredAsync()
    {
        try { _rules = await DdlWatch.ListIgnoredAsync(_dataFolder, CancellationToken.None); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException) { SetStatus("Não foi possível ler a lista de ignorados: " + ex.Message); return; }
        _ignored.Items.Clear();
        foreach (var r in _rules)
            _ignored.Items.Add($"Req {r.Req}  ·  {r.Folder ?? AllFolders}  ·  desde {r.Date.LocalDateTime:dd/MM/yyyy}" + (r.Note.Length > 0 ? "  ·  " + r.Note : ""));
    }
}
