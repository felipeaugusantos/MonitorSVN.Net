using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MonitorSVN.Services;

namespace MonitorSVN;

/// <summary>Aba Configuracoes: indice lateral, procurar pasta, validacao ao sair do campo, selo de teste e mostrar senha.</summary>
public partial class MainWindow
{
    private Dictionary<TextBlock, (TextBlock Badge, string Ok)> _badges = new();

    private void InitSettingsUx()
    {
        _badges = new()
        {
            [txtSvnTest] = (badgeSvn, "Conectado"),
            [txtJenkinsTest] = (badgeJenkins, "Conectado"),
            [txtFoldersTest] = (badgePastas, "Acessíveis"),
            [txtDbTest] = (badgeDdl, "Conectado"),
        };
        foreach (var (b, _) in _badges.Values) SetBadge(b, "Não testado", "TextMutedBrush", "NeutralSoftBrush");

        Hook(txtSvnUrl, errSvnUrl, v => Task.FromResult(SettingsValidation.Url(v)));
        Hook(txtBuildUrl, errBuildUrl, v => Task.FromResult(SettingsValidation.Url(v)));
        Hook(txtJenkinsUrl, errJenkinsUrl, v => Task.FromResult(SettingsValidation.Url(v)));
        Hook(txtScanMinutes, errScan, v => Task.FromResult(SettingsValidation.Minutes(v)));
        Hook(txtSlowMinutes, errSlow, v => Task.FromResult(SettingsValidation.Minutes(v)));
        Hook(txtRoot, errRoot, FolderError);
        Hook(txtControl, errControl, FolderError);
        Hook(txtUpdate, errUpdate, FolderError);
    }

    private void Hook(TextBox box, TextBlock err, Func<string, Task<string?>> check)
    {
        box.TextChanged += (_, _) => ShowFieldError(box, err, null);
        box.LostFocus += async (_, _) =>
        {
            var text = box.Text;
            string? msg;
            try { msg = await check(text); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { msg = null; }
            if (box.Text == text) ShowFieldError(box, err, msg);
        };
    }

    private static void ShowFieldError(TextBox box, TextBlock err, string? msg)
    {
        err.Text = msg ?? "";
        err.Visibility = msg is null ? Visibility.Collapsed : Visibility.Visible;
        if (msg is null) box.ClearValue(Control.BorderBrushProperty);
        else box.SetResourceReference(Control.BorderBrushProperty, "DangerBrush");
        System.Windows.Automation.AutomationProperties.SetHelpText(box, msg ?? "");
    }

    /// <summary>Pasta vazia e aceita; senao precisa existir (consulta com limite de tempo, pois pode ser de rede).</summary>
    private static async Task<string?> FolderError(string text)
    {
        var t = text.Trim();
        if (t.Length == 0) return null;
        var check = Task.Run(() => Directory.Exists(t));
        var done = await Task.WhenAny(check, Task.Delay(TimeSpan.FromSeconds(4)));
        if (done != check) return "Sem resposta da pasta (rede lenta ou fora do ar).";
        return check.Result ? null : "Pasta não encontrada ou sem acesso.";
    }

    private void SetBadge(TextBlock badge, string text, string fg, string bg)
    {
        badge.Text = text;
        badge.SetResourceReference(TextBlock.ForegroundProperty, fg);
        if (badge.Parent is Border b) b.SetResourceReference(Border.BackgroundProperty, bg);
    }

    /// <summary>Chamado por ShowTest: reflete o resultado do teste no selo do cartao.</summary>
    private void UpdateBadge(TextBlock target, ConnectionTestResult r)
    {
        if (!_badges.TryGetValue(target, out var m)) return;
        if (r.Ok) SetBadge(m.Badge, "✓ " + m.Ok, "SuccessBrush", "SuccessSoftBrush");
        else SetBadge(m.Badge, "✗ Falhou", "DangerBrush", "DangerSoftBrush");
    }

    private void SettingsNav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string name } || FindName(name) is not FrameworkElement section) return;
        var y = section.TransformToAncestor(leftContent).Transform(new Point(0, 0)).Y;
        leftScroll.ScrollToVerticalOffset(Math.Max(0, y - 6));
    }

    private void BtnBrowse_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string name } || FindName(name) is not TextBox box) return;
        var dlg = new OpenFolderDialog { Title = "Escolher pasta" };
        if (box.Text.Trim().Length > 0) dlg.InitialDirectory = box.Text.Trim();
        if (dlg.ShowDialog(this) == true) box.Text = dlg.FolderName;
    }

    private void TglShowPassword_Changed(object sender, RoutedEventArgs e)
    {
        var show = tglShowPassword.IsChecked == true;
        if (show) txtPasswordPlain.Text = pwdPassword.Password;
        else pwdPassword.Password = txtPasswordPlain.Text;
        txtPasswordPlain.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        pwdPassword.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        tglShowPassword.ToolTip = show ? "Ocultar a senha" : "Mostrar a senha";
    }

    private void TxtPasswordPlain_Changed(object sender, TextChangedEventArgs e)
    {
        if (txtPasswordPlain.Visibility == Visibility.Visible) pwdPassword.Password = txtPasswordPlain.Text;
    }
}
