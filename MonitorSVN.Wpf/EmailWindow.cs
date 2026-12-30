using System.Windows;
using System.Windows.Controls;
using MonitorSVN.Models;
using MonitorSVN.Services;

namespace MonitorSVN;

/// <summary>Configura os avisos por e-mail (SMTP) e no Google Chat (webhook): destino, modelo da mensagem e envio de teste.</summary>
public sealed class EmailWindow : Window
{
    private readonly AppSettings _settings;
    private readonly CheckBox _enabled = new() { Content = "Enviar e-mail quando uma versão terminar com erro ou um build demorar" };
    private readonly TextBox _host = new();
    private readonly TextBox _port = new() { Width = 80, MaxLength = 5 };
    private readonly CheckBox _ssl = new() { Content = "Usar SSL/TLS", VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(4, 38, 0, 0) };
    private readonly TextBox _user = new();
    private readonly PasswordBox _password = new();
    private readonly TextBox _from = new();
    private readonly TextBox _to = new();
    private readonly TextBox _emailTemplate = NewTemplateBox();
    private readonly TextBlock _emailPreview = new();
    private readonly CheckBox _chatEnabled = new() { Content = "Enviar também para um espaço do Google Chat" };
    private readonly PasswordBox _webhook = new();
    private readonly TextBox _chatTemplate = NewTemplateBox();
    private readonly TextBlock _chatPreview = new();
    private readonly CheckBox _notifySuccess = new() { Content = "Avisar também quando uma versão for gerada com sucesso", ToolTip = "Vale para o balão da bandeja, o e-mail e o Chat", Margin = new Thickness(0, 4, 0, 10) };
    private readonly TextBlock _mailOff = NewOffNote();
    private readonly TextBlock _chatOff = NewOffNote();
    private string _baseline = "";
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Button _test = new() { Content = "Testar e-mail", MinWidth = 120, Height = 28, Padding = new Thickness(14, 0, 14, 0) };
    private readonly Button _testChat = new() { Content = "Testar Chat", MinWidth = 120, Height = 28, Padding = new Thickness(14, 0, 14, 0) };
    private readonly TextBlock _mailResult = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly TextBlock _chatResult = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private readonly Border _mailBadge = NewBadge();
    private readonly Border _chatBadge = NewBadge();
    private TabControl _tabs = new();

    private static TextBox NewTemplateBox() => new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 50, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalContentAlignment = VerticalAlignment.Top, Padding = new Thickness(8, 6, 8, 6)
    };

    public EmailWindow(Window owner, AppSettings settings)
    {
        _settings = settings;
        UiKit.StyleDialog(this, owner, "Avisos", 700);

        _notifySuccess.IsChecked = settings.NotifySuccess;
        _enabled.IsChecked = settings.EmailEnabled;
        _host.Text = settings.SmtpHost;
        _port.Text = settings.SmtpPort.ToString();
        _ssl.IsChecked = settings.SmtpSsl;
        _user.Text = settings.SmtpUser;
        _password.Password = settings.SmtpPassword;
        _from.Text = settings.EmailFrom;
        _to.Text = settings.EmailTo;
        _emailTemplate.Text = AlertTemplate.Or(settings.EmailLineTemplate);
        _chatEnabled.IsChecked = settings.ChatEnabled;
        _webhook.Password = settings.ChatWebhook;
        _chatTemplate.Text = AlertTemplate.Or(settings.ChatLineTemplate);

        // ---- aba E-mail
        var mailBody = new StackPanel();
        mailBody.Children.Add(Row((Field("Servidor SMTP", _host, "Ex.: smtp.office365.com"), 3), (Field("Porta", _port), 1), (_ssl, 0)));
        mailBody.Children.Add(Row((Field("Usuário", _user, "Deixe vazio se o servidor não exige login."), 1),
            (Field("Senha", UiKit.PasswordField(_password, "SMTP"), "Guardada protegida; só este usuário do Windows lê."), 1)));
        mailBody.Children.Add(Row((Field("Remetente", _from), 1), (Field("Destinatários", _to, "Separe por ponto e vírgula."), 1)));
        AddTemplate(mailBody, _emailTemplate, _emailPreview);
        var mail = TabPage(_enabled, _mailOff, mailBody, _test, _mailResult);

        // ---- aba Google Chat
        var chatBody = new StackPanel();
        chatBody.Children.Add(Field("Endereço do webhook", UiKit.PasswordField(_webhook, "webhook do Chat"),
            "No Chat: espaço > Apps e integrações > Webhooks. Funciona como senha do espaço: não compartilhe."));
        AddTemplate(chatBody, _chatTemplate, _chatPreview);
        var hook = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 8, 0, 0), Text = "No Chat, *texto* fica em negrito." };
        hook.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        chatBody.Children.Add(hook);
        var chat = TabPage(_chatEnabled, _chatOff, chatBody, _testChat, _chatResult);

        var tabs = new TabControl();
        tabs.SetResourceReference(StyleProperty, "PageTabs");
        tabs.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "PageTab");
        tabs.Items.Add(new TabItem { Header = TabHeader("E-mail", _mailBadge), Content = mail });
        tabs.Items.Add(new TabItem { Header = TabHeader("Google Chat", _chatBadge), Content = chat });
        _tabs = tabs;
        foreach (var (check, badge, body, off) in new[] { (_enabled, _mailBadge, mailBody, _mailOff), (_chatEnabled, _chatBadge, chatBody, _chatOff) })
        {
            void Refresh()
            {
                var on = check.IsChecked == true;
                SetBadge(badge, on ? "Ativado" : "Desativado", on);
                body.Opacity = on ? 1 : 0.55;   // so esmaece: da para configurar antes de ligar
                off.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            }
            check.Checked += (_, _) => Refresh();
            check.Unchecked += (_, _) => Refresh();
            Refresh();
        }

        var panel = new StackPanel { Margin = new Thickness(20, 12, 20, 0) };
        var allLead = new TextBlock { Text = "Todos os canais", FontWeight = FontWeights.SemiBold, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 2) };
        panel.Children.Add(allLead);
        panel.Children.Add(_notifySuccess);
        panel.Children.Add(tabs);
        var note = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 10, 0, 0),
            Text = "Cada versão gera um aviso só. Gmail e Office 365 pedem senha de aplicativo, não a senha normal.",
            ToolTip = "Cada versão gera um aviso só, igual ao balão da bandeja. Se o envio falhar, o app mostra o motivo na faixa " +
                      "de aviso e não tenta de novo aquele aviso."
        };
        note.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        panel.Children.Add(note);
        panel.Children.Add(_status);

        var ok = new Button { Content = "Salvar", MinWidth = 96, Height = 34, IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        ok.SetResourceReference(StyleProperty, "PrimaryButton");
        ok.ToolTip = "Salvar (Ctrl+S)";
        var cancel = new Button { Content = "Cancelar", MinWidth = 96, Height = 34, IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(20, 12, 20, 16) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        // a janela nunca passa da tela (notebook de 768 px): o conteudo rola e os botoes ficam sempre visiveis
        MaxHeight = SystemParameters.WorkArea.Height - 40;
        var scroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var line = new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom };
        line.SetResourceReference(Border.BackgroundProperty, "BorderBrush");
        Grid.SetRow(buttons, 1);
        Grid.SetRow(line, 1);
        root.Children.Add(scroll);
        root.Children.Add(buttons);
        root.Children.Add(line);
        Content = root;

        Hook(_port, SettingsValidation.Port);
        Hook(_from, t => t.Trim().Length > 0 ? SettingsValidation.EmailList(t) : null);
        Hook(_to, SettingsValidation.EmailList);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.S && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control) { Save(); e.Handled = true; }
        };
        foreach (var (el, name) in new (DependencyObject, string)[]
        {
            (_enabled, "Ativar avisos por e-mail"), (_chatEnabled, "Ativar avisos no Google Chat"), (_host, "Servidor SMTP"), (_port, "Porta SMTP"),
            (_ssl, "Usar SSL/TLS"), (_user, "Usuário do SMTP"), (_from, "Remetente"), (_to, "Destinatários"), (_emailTemplate, "Mensagem do aviso por e-mail"),
            (_chatTemplate, "Mensagem do aviso no Chat"), (_test, "Testar e-mail"), (_testChat, "Testar Chat"), (_notifySuccess, "Avisar também quando gerada com sucesso"),
            (ok, "Salvar"), (cancel, "Cancelar"),
        })
            System.Windows.Automation.AutomationProperties.SetName(el, name);

        Hook(_webhook, SettingsValidation.Webhook);
        _emailTemplate.TextChanged += (_, _) => RefreshPreviews();
        _chatTemplate.TextChanged += (_, _) => RefreshPreviews();
        RefreshPreviews();

        _test.Click += async (_, _) => await TestAsync();
        _testChat.Click += async (_, _) => await TestChatAsync();
        ok.Click += (_, _) => Save();

        // titulo "Avisos — alterado" enquanto houver mudanca nao salva (so aparencia)
        _baseline = Snapshot();
        void Dirty(object? s, EventArgs e) => Title = Snapshot() == _baseline ? "Avisos" : "Avisos — alterado";
        foreach (var tb in new[] { _host, _port, _user, _from, _to, _emailTemplate, _chatTemplate }) tb.TextChanged += (s, e) => Dirty(s, e);
        foreach (var pb in new[] { _password, _webhook }) pb.PasswordChanged += (s, e) => Dirty(s, e);
        foreach (var cb in new[] { _enabled, _ssl, _chatEnabled, _notifySuccess }) { cb.Checked += (s, e) => Dirty(s, e); cb.Unchecked += (s, e) => Dirty(s, e); }
    }

    private string Snapshot() => string.Join("\u001f", _enabled.IsChecked, _host.Text, _port.Text, _ssl.IsChecked, _user.Text, _password.Password,
        _from.Text, _to.Text, _emailTemplate.Text, _chatEnabled.IsChecked, _webhook.Password, _chatTemplate.Text, _notifySuccess.IsChecked);

    private static TextBlock NewOffNote()
    {
        var t = new TextBlock { Text = "Desativado: os campos continuam editáveis, mas nada é enviado.", FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        return t;
    }

    private static Border NewBadge() => new()
    {
        Child = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold }, CornerRadius = new CornerRadius(9),
        Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
    };

    private static void SetBadge(Border badge, string text, bool on)
    {
        var t = (TextBlock)badge.Child;
        t.Text = text;
        t.SetResourceReference(TextBlock.ForegroundProperty, on ? "SuccessBrush" : "TextMutedBrush");
        badge.SetResourceReference(Border.BackgroundProperty, on ? "SuccessSoftBrush" : "NeutralSoftBrush");
        System.Windows.Automation.AutomationProperties.SetName(badge, "Canal " + text.ToLowerInvariant());
    }

    private static StackPanel TabHeader(string title, Border badge)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(badge);
        return sp;
    }

    /// <summary>Pagina da aba: interruptor do canal em destaque, campos, e o botao de teste com o resultado ao lado.</summary>
    private static StackPanel TabPage(CheckBox toggle, UIElement offNote, UIElement body, Button test, TextBlock result)
    {
        toggle.FontWeight = FontWeights.SemiBold;
        toggle.Margin = new Thickness(0, 14, 0, 4);
        var testRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
        testRow.Children.Add(test);
        testRow.Children.Add(result);
        var page = new StackPanel();
        page.Children.Add(toggle);
        page.Children.Add(offNote);
        page.Children.Add(body);
        page.Children.Add(testRow);
        return page;
    }

    private static StackPanel Field(string label, FrameworkElement control, string? hint = null)
    {
        control.Width = double.NaN;
        control.HorizontalAlignment = HorizontalAlignment.Stretch;
        var sp = new StackPanel();
        sp.Children.Add(Label(label));
        sp.Children.Add(control);
        if (hint is not null)
        {
            var h = new TextBlock { Text = hint, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            h.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
            sp.Children.Add(h);
        }
        return sp;
    }

    private static Grid Row(params (UIElement El, double Weight)[] cols)
    {
        var g = new Grid();
        for (var i = 0; i < cols.Length; i++)
        {
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = cols[i].Weight > 0 ? new GridLength(cols[i].Weight, GridUnitType.Star) : GridLength.Auto });
            if (cols[i].El is FrameworkElement fe && i < cols.Length - 1) fe.Margin = new Thickness(0, 0, 10, 0);
            Grid.SetColumn(cols[i].El, i);
            g.Children.Add(cols[i].El);
        }
        return g;
    }

    private static TextBlock Label(string text)
    {
        var l = new TextBlock { Text = text, FontSize = 12.5, Margin = new Thickness(0, 10, 0, 4) };
        l.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        return l;
    }

    /// <summary>Validacao ao sair do campo: borda vermelha e mensagem embaixo; so avisa, o Salvar continua com as suas regras.</summary>
    private void Hook(FrameworkElement box, Func<string, string?> check)
    {
        var err = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
        err.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        // a mensagem entra logo apos o campo no StackPanel do Field (o campo pode estar dentro de uma Grid, como a senha)
        DependencyObject child = box;
        while (child is FrameworkElement { Parent: { } up } && up is not StackPanel) child = up;
        if (child is FrameworkElement { Parent: StackPanel sp }) sp.Children.Insert(sp.Children.IndexOf(child as UIElement) + 1, err);
        void Show(string? msg)
        {
            err.Text = msg ?? "";
            err.Visibility = msg is null ? Visibility.Collapsed : Visibility.Visible;
            if (box is Control c)
            {
                if (msg is null) c.ClearValue(Control.BorderBrushProperty); else c.SetResourceReference(Control.BorderBrushProperty, "DangerBrush");
            }
        }
        string Text() => box switch { TextBox t => t.Text, PasswordBox pb => pb.Password, _ => "" };
        box.LostFocus += (_, _) => Show(check(Text()));
        if (box is TextBox tb) tb.TextChanged += (_, _) => { if (err.Visibility == Visibility.Visible) Show(null); };
    }

    /// <summary>Caixa do modelo da mensagem, campos que se inserem com um clique, exemplo ja preenchido e botao de voltar ao padrao.</summary>
    private void AddTemplate(StackPanel parent, TextBox box, TextBlock preview)
    {
        parent.Children.Add(Label("Mensagem de cada aviso (uma linha por versão)"));
        parent.Children.Add(box);

        var chips = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        var lead = new TextBlock { Text = "Inserir campo:", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 4) };
        lead.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        chips.Children.Add(lead);
        foreach (var f in AlertTemplate.Fields)
        {
            var chip = new Button { Content = "{" + f + "}", Height = 28, MinHeight = 0, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 6, 4), FontSize = 12.5,
                ToolTip = "Insere {" + f + "} onde está o cursor" };
            System.Windows.Automation.AutomationProperties.SetName(chip, "Inserir campo " + f);
            chip.Click += (_, _) => { box.SelectedText = "{" + f + "}"; box.CaretIndex = box.SelectionStart + box.SelectionLength; box.Focus(); };
            chips.Children.Add(chip);
        }
        parent.Children.Add(chips);
        var help = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 0),
            Text = "Um trecho entre [colchetes] só aparece se o campo tiver valor.",
            ToolTip = "Ex.: [ Responsável: {responsavel}] some quando não há responsável."
        };
        help.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        parent.Children.Add(help);

        var previewRow = new DockPanel { LastChildFill = true };
        var reset = new Button { Content = "Voltar ao padrão", Height = 28, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 6, 0, 0) };
        reset.Click += (_, _) => box.Text = AlertTemplate.DefaultLine;
        DockPanel.SetDock(reset, Dock.Right);
        previewRow.Children.Add(reset);
        previewRow.Children.Add(Label("Como vai ficar (exemplo)"));
        parent.Children.Add(previewRow);
        preview.TextWrapping = TextWrapping.Wrap;
        var frame = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 8, 10, 8), Child = preview };
        frame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        parent.Children.Add(frame);
    }

    private void RefreshPreviews()
    {
        var d = Draft();
        Preview(_emailTemplate, _emailPreview, d);
        Preview(_chatTemplate, _chatPreview, d);
    }

    private void Preview(TextBox box, TextBlock target, AppSettings d)
    {
        if (AlertTemplate.UnknownField(box.Text) is { } unknown)
        {
            target.Text = $"Campo desconhecido: {{{unknown}}}";
            target.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            return;
        }
        target.Text = "• " + AlertTemplate.Preview(box.Text, d);
        target.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
    }

    private AppSettings Draft()
    {
        var port = int.TryParse(_port.Text.Trim(), out var p) ? p : 0;
        return new AppSettings
        {
            EmailEnabled = _enabled.IsChecked == true, SmtpHost = _host.Text.Trim(), SmtpPort = port,
            SmtpSsl = _ssl.IsChecked == true, SmtpUser = _user.Text.Trim(), SmtpPassword = _password.Password,
            EmailFrom = _from.Text.Trim(), EmailTo = _to.Text.Trim(), EmailLineTemplate = _emailTemplate.Text.Trim(),
            ChatEnabled = _chatEnabled.IsChecked == true, ChatWebhook = _webhook.Password.Trim(),
            ChatLineTemplate = _chatTemplate.Text.Trim(),
            NotifySuccess = _notifySuccess.IsChecked == true,
            JenkinsUrl = _settings.JenkinsUrl
        };
    }

    private static void ShowIn(TextBlock target, string text, bool error)
    {
        target.Text = (error ? "✗ " : text == "Enviando…" ? "" : "✓ ") + text;
        target.SetResourceReference(TextBlock.ForegroundProperty, error ? "DangerBrush" : text == "Enviando…" ? "TextMutedBrush" : "SuccessBrush");
    }

    private void Show(string text, bool error)
    {
        _status.Text = text;
        _status.SetResourceReference(TextBlock.ForegroundProperty, error ? "DangerBrush" : "SuccessBrush");
    }

    private async Task TestAsync()
    {
        var d = Draft();
        if (EmailNotifier.Validate(d) is { } problem) { ShowIn(_mailResult, problem, true); return; }
        if (AlertTemplate.UnknownField(d.EmailLineTemplate) is { } unknown) { ShowIn(_mailResult, $"Campo desconhecido no modelo: {{{unknown}}}", true); return; }
        _test.IsEnabled = false;
        _test.Content = "Testando…";
        ShowIn(_mailResult, "Enviando…", false);
        try
        {
            await EmailNotifier.SendAsync(d, "Monitor SVN: e-mail de teste",
                "Mensagem de teste. Assim vai aparecer cada aviso:" + Environment.NewLine + Environment.NewLine +
                "• " + AlertTemplate.Preview(d.EmailLineTemplate, d));
            ShowIn(_mailResult, "Teste enviado para " + string.Join(", ", EmailNotifier.ParseRecipients(d.EmailTo)) + ".", false);
            AppLog.Info($"Teste de e-mail enviado ({EmailNotifier.ParseRecipients(d.EmailTo).Count} destinatario(s), servidor {d.SmtpHost}:{d.SmtpPort}).");
        }
        catch (Exception ex)
        {
            ShowIn(_mailResult, "Falhou: " + (ex.InnerException?.Message ?? ex.Message), true);
            AppLog.Warn($"Teste de e-mail falhou (servidor {d.SmtpHost}:{d.SmtpPort}).", ex);
        }
        finally { _test.IsEnabled = true; _test.Content = "Testar e-mail"; }
    }

    private async Task TestChatAsync()
    {
        var d = Draft();
        if (ChatNotifier.Validate(d) is { } problem) { ShowIn(_chatResult, problem, true); return; }
        if (AlertTemplate.UnknownField(d.ChatLineTemplate) is { } unknown) { ShowIn(_chatResult, $"Campo desconhecido no modelo: {{{unknown}}}", true); return; }
        _testChat.IsEnabled = false;
        _testChat.Content = "Testando…";
        ShowIn(_chatResult, "Enviando…", false);
        try
        {
            await ChatNotifier.SendAsync(d, "*Monitor SVN: mensagem de teste*" + Environment.NewLine +
                "• " + AlertTemplate.Preview(d.ChatLineTemplate, d));
            ShowIn(_chatResult, "Teste enviado ao espaço do Chat. Confira se a mensagem apareceu lá.", false);
            AppLog.Info("Teste do Google Chat enviado.");
        }
        catch (Exception ex)
        {
            ShowIn(_chatResult, "Falhou: " + (ex.InnerException?.Message ?? ex.Message), true);
            // sem a excecao completa: a mensagem de HttpRequestException pode trazer o endereco do webhook
            AppLog.Warn("Teste do Google Chat falhou: " + (ex is System.Net.Http.HttpRequestException h && h.StatusCode is { } code ? $"HTTP {(int)code}" : ex.GetType().Name));
        }
        finally { _testChat.IsEnabled = true; _testChat.Content = "Testar Chat"; }
    }

    private void Save()
    {
        var d = Draft();
        // desligado, aceita campos incompletos; ligado, so salva configuracao que consegue enviar
        if (d.EmailEnabled && EmailNotifier.Validate(d) is { } problem) { _tabs.SelectedIndex = 0; Show(problem, true); return; }
        if (d.ChatEnabled && ChatNotifier.Validate(d) is { } chatProblem) { _tabs.SelectedIndex = 1; Show(chatProblem, true); return; }
        foreach (var t in new[] { d.EmailLineTemplate, d.ChatLineTemplate })
            if (AlertTemplate.UnknownField(t) is { } unknown) { Show($"Campo desconhecido no modelo: {{{unknown}}}", true); return; }

        _settings.EmailEnabled = d.EmailEnabled;
        _settings.SmtpHost = d.SmtpHost;
        _settings.SmtpPort = d.SmtpPort is >= 1 and <= 65535 ? d.SmtpPort : 587;
        _settings.SmtpSsl = d.SmtpSsl;
        _settings.SmtpUser = d.SmtpUser;
        _settings.SmtpPassword = d.SmtpPassword;
        _settings.EmailFrom = d.EmailFrom;
        _settings.EmailTo = d.EmailTo;
        _settings.NotifySuccess = d.NotifySuccess;
        _settings.ChatEnabled = d.ChatEnabled;
        _settings.ChatWebhook = d.ChatWebhook;
        // igual ao padrao = guarda vazio, para acompanhar melhorias do padrao no futuro
        _settings.EmailLineTemplate = d.EmailLineTemplate == AlertTemplate.DefaultLine ? "" : d.EmailLineTemplate;
        _settings.ChatLineTemplate = d.ChatLineTemplate == AlertTemplate.DefaultLine ? "" : d.ChatLineTemplate;
        DialogResult = true;
    }
}
