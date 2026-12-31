using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MonitorSVN.Models;
using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

/// <summary>
/// Capturas das janelas nos dois temas, para revisar o visual. So roda quando MSVN_SHOTS aponta uma pasta
/// (a CI publica o resultado como artefato "telas"). Todos os dados sao ficticios.
/// </summary>
public class ScreenshotTests
{
    [Fact]
    public void Capture_windows_in_both_themes()
    {
        var output = Environment.GetEnvironmentVariable("MSVN_SHOTS");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);

        var errors = new List<string>();
        var thread = new Thread(() =>
        {
            try { CaptureAll(output, errors); }
            catch (Exception ex) { errors.Add(ex.ToString()); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        File.WriteAllLines(Path.Combine(output, "erros.txt"), errors);
        Assert.Empty(errors);
    }

    private static void CaptureAll(string output, List<string> errors)
    {
        var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();

        var root = Path.Combine(Path.GetTempPath(), "msvn_telas");
        if (Directory.Exists(root)) Directory.Delete(root, true);
        var generation = Path.Combine(root, "VERSOES_FECHADAS");
        var data = Path.Combine(root, "dados");
        var target = Path.Combine(root, "rede");
        const string version = "379.48.2.30.74.150.100.22";
        var project = Path.Combine(generation, version);
        Directory.CreateDirectory(project);
        Directory.CreateDirectory(target);
        foreach (var n in new[] { "Autcom", "AutcomTinta", "Autban" }) File.WriteAllText(Path.Combine(project, n + ".zip"), "x");
        var templates = new List<string> { "_72_Modelo", "_74_Modelo" };
        foreach (var t in templates)
        {
            var cmd = Path.Combine(generation, t, "comandosCMD");
            Directory.CreateDirectory(cmd);
            File.WriteAllText(Path.Combine(generation, t, "_FechamentoArquivos.bat"), "set ExeclibExemplo=0\r\n:: extensão dll\r\n");
            File.WriteAllText(Path.Combine(generation, t, "_ComandosBKP.txt"), ":: geração\r\necho fim\r\n");
            File.WriteAllText(Path.Combine(cmd, "libExemplo.cmd"), "signtool sign libExemplo.dll\r\n");
        }

        var entries = new List<LogEntry>
        {
            new() { Author = "ana", Version = version, Timestamp = DateTime.Now.AddHours(-1), Status = BuildStatus.InProgress },
            new() { Author = "bia", Version = "379.48.2.30.74.111.196", Timestamp = DateTime.Now.AddHours(-3), Status = BuildStatus.Pending },
        };
        var settings = new AppSettings
        {
            GenerationRoot = generation, JenkinsUrl = "", BuildUrlTemplate = "", SvnUrl = "svn://exemplo",
            EmailEnabled = true, SmtpHost = "smtp.exemplo.com", ScriptsRoot = generation
        };
        var store = new SettingsStore(data);
        store.Save(settings);
        store.SaveEntries(entries);
        Environment.SetEnvironmentVariable("MONITORSVN_DATA", data);

        var notices = new NoticeCenter();
        for (var k = 0; k < 8; k++)
            notices.Add((NoticeKind)(k % 4), (NoticeSeverity)(k % 3), "Aviso de exemplo " + k, "REQ 4743" + k + " linha\nmais", DateTime.Now.AddHours(-k * 7));

        foreach (var dark in new[] { false, true })
        {
            ThemeManager.Apply(dark);
            settings.Theme = dark ? "Dark" : "Light";
            store.Save(settings);
            var theme = dark ? "escuro" : "claro";

            void Shot(string name, Func<Window> create, Action<Window>? prepare = null)
            {
                try
                {
                    var w = create();
                    w.ShowActivated = false;
                    w.Show();
                    Pump(700);
                    if (prepare is not null) { prepare(w); Pump(700); }
                    Save(w, Path.Combine(output, $"{name}-{theme}.png"));
                    w.Close();
                }
                catch (Exception ex) { errors.Add($"{name} ({theme}): {ex}"); }
            }

            Shot("principal", () => new MainWindow());
            Shot("configuracoes", () => new MainWindow(), w => ((System.Windows.Controls.TabControl)w.FindName("tabs")).SelectedIndex = 1);
            Shot("copiar", () => new CopyWindow(null!, project, false, new[] { target }));
            Shot("incluir-lib", () => new IncluirLibWindow(null!, settings, templates, templates[0], new List<LogEntry>()));
            Shot("remover-lib", () => new RemoverLibWindow(null!, settings, "libExemplo", templates, templates[0], new List<LogEntry>()));
            Shot("scripts", () => new ScriptsWindow(null!, settings, () => { }, new ScriptsRunStore(data)));
            Shot("ddl", () => new DdlWindow(null!, settings, data));
            Shot("consulta-svn", () => new ConsultaSvnWindow(null!, settings, () => entries, _ => null, data));
            Shot("modelos", () => new ModelosWindow(null!, settings, entries));
            Shot("avisos", () => new NoticesWindow(null!, notices, _ => { }));
            Shot("resumo", () => new ResumoWindow(null!, entries));
            Shot("email", () => new EmailWindow(null!, settings));
            Shot("sobre", () => new AboutWindow(null!, data, null, null, settings, "Monitorando"));
            Shot("previa-script", () => new Window
            {
                Width = 700, Height = 420, Background = (Brush)app.Resources["SurfaceBrush"], Foreground = (Brush)app.Resources["TextBrush"],
                Content = new System.Windows.Controls.StackPanel
                {
                    Margin = new Thickness(16),
                    Children =
                    {
                        new System.Windows.Controls.Expander
                        {
                            Header = "Ver script: BANCO_AUTCOM_379_48.sql", IsExpanded = true,
                            Content = new System.Windows.Controls.TextBox
                            {
                                IsReadOnly = true, AcceptsReturn = true, MaxHeight = 280, FontFamily = new FontFamily("Consolas"),
                                VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
                                Text = "-- exemplo\r\nALTER TABLE TABELA_EXEMPLO\r\n  ADD COLUMN CAMPO_A INT NULL,\r\n  ADD COLUMN CAMPO_B VARCHAR(20);\r\n\r\nUPDATE TABELA_EXEMPLO SET CAMPO_A = 0;"
                            }
                        },
                        new System.Windows.Controls.Expander { Header = "Texto completo (para copiar ou mandar ao suporte)", Margin = new Thickness(0, 8, 0, 0) }
                    }
                }
            });
            Shot("entrada", () => Private<InputDialog>("Ignorar usuário", "Usuário (para vários, separe com ;):", ""));
            Shot("mensagem", () => Private<MessageDialog>("Atenção", "Deseja continuar com a cópia?", "", "WarningBrush", true));
        }
        app.Shutdown();
    }

    private static T Private<T>(params object[] args) where T : Window =>
        (T)Activator.CreateInstance(typeof(T), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null, args, null)!;

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void Save(Window w, string path)
    {
        var width = (int)Math.Ceiling(w.ActualWidth);
        var height = (int)Math.Ceiling(w.ActualHeight);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(w);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
