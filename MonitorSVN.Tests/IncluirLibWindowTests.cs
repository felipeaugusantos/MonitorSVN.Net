using System.Windows;
using MonitorSVN.Models;
using Xunit;

namespace MonitorSVN.Tests;

public class IncluirLibWindowTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(12)]
    public void Window_builds_and_shows_with_any_number_of_models(int models)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var settings = new AppSettings { GenerationRoot = Path.Combine(Path.GetTempPath(), "msvn_no_such_" + Guid.NewGuid().ToString("N")) };
                var names = Enumerable.Range(0, models).Select(i => "_" + i + "_Modelo").ToList();
                var w = new IncluirLibWindow(null!, settings, names, names.FirstOrDefault(), new List<LogEntry>());
                w.Measure(new Size(700, 900));
                w.Arrange(new Rect(0, 0, 700, 900));
                w.UpdateLayout();
                Assert.Equal("Incluir lib nos modelos", w.Title);
                Assert.False(w.Applied);
                w.ShowActivated = false;
                w.Show();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                w.Close();
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }
}

public class RemoverLibWindowTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(12)]
    public void Window_builds_and_shows_with_any_number_of_models(int models)
    {
        Exception? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var settings = new AppSettings { GenerationRoot = Path.Combine(Path.GetTempPath(), "msvn_no_such_" + Guid.NewGuid().ToString("N")) };
                var names = Enumerable.Range(0, models).Select(i => "_" + i + "_Modelo").ToList();
                var w = new RemoverLibWindow(null!, settings, "libTeste", names, names.FirstOrDefault(), new List<LogEntry>());
                w.Measure(new Size(700, 900));
                w.Arrange(new Rect(0, 0, 700, 900));
                w.UpdateLayout();
                Assert.Equal("Remover lib dos modelos", w.Title);
                Assert.False(w.Applied);
                w.ShowActivated = false;
                w.Show();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                w.Close();
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }
}

public class LibWindowsPreviewTests
{
    [Fact]
    public void Grouped_models_and_the_side_by_side_preview_work()
    {
        Exception? error = null;
        var dir = Path.Combine(Path.GetTempPath(), "msvn_lw_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var t = new Thread(() =>
        {
            try
            {
                var settings = new AppSettings { GenerationRoot = Path.Combine(dir, "nada") };
                var names = new List<string> { "_74_Modelo", "_75_Modelo", "_74_Boleto", "_75_Boleto" };
                var bat = Path.Combine(dir, "a.bat");
                File.WriteAllText(bat, "um\r\ndois");
                foreach (var kind in new[] { "inc", "rem" })
                {
                    Window w = kind == "inc"
                        ? new IncluirLibWindow(null!, settings, names, null, new List<LogEntry>())
                        : new RemoverLibWindow(null!, settings, "libX", names, null, new List<LogEntry>());
                    w.Measure(new Size(760, 900));
                    w.Arrange(new Rect(0, 0, 760, 900));
                    w.UpdateLayout();
                    w.ShowActivated = false;
                    w.Show();
                    const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                    var type = w.GetType();
                    var plans = new List<MonitorSVN.Services.TemplatePlan>
                    {
                        new() { Template = "_74_Modelo", BatPath = bat, NewBat = "um\r\ndois\r\ntres", IsRemoval = kind == "rem" },
                        new() { Template = "_75_Modelo", AlreadyExists = kind == "inc", NotFound = kind == "rem" }
                    };
                    type.GetMethod("ShowPlans", F)!.Invoke(w, new object[] { plans });
                    var list = (System.Windows.Controls.ListBox)type.GetField("_planList", F)!.GetValue(w)!;
                    var diff = (System.Windows.Controls.RichTextBox)type.GetField("_diffBox", F)!.GetValue(w)!;
                    Assert.Equal(2, list.Items.Count);
                    list.SelectedIndex = 0;
                    Assert.Equal(System.Windows.Visibility.Visible, diff.Visibility);
                    var only = (System.Windows.Controls.CheckBox)type.GetField("_onlyChanged", F)!.GetValue(w)!;
                    only.IsChecked = true;
                    type.GetMethod("RebuildPlanList", F)!.Invoke(w, null);
                    Assert.Single(list.Items);
                    var check = (System.Windows.Controls.TextBlock)type.GetField("_check", F)!.GetValue(w)!;
                    Assert.Contains("1 a alterar", check.Text);
                    // o modelo marcado ganha o check, sem usar o estilo do botao de acao
                    var chips = (Dictionary<string, System.Windows.Controls.Button>)type.GetField("_chips", F)!.GetValue(w)!;
                    var chosen = (HashSet<string>)type.GetField("_chosen", F)!.GetValue(w)!;
                    foreach (var kv in chips)
                        Assert.Equal(chosen.Contains(kv.Key), ((System.Windows.Controls.TextBlock)kv.Value.Content).Text.StartsWith("✓ "));
                    if (kind == "inc")
                    {
                        // tipos prontos: as pastas calculadas ficam recolhidas ate pedir
                        var detail = (System.Windows.Controls.StackPanel)type.GetField("_pathsDetail", F)!.GetValue(w)!;
                        Assert.Equal(System.Windows.Visibility.Collapsed, detail.Visibility);
                        var toggle = (System.Windows.Controls.Button)type.GetField("_pathsToggle", F)!.GetValue(w)!;
                        toggle.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        Assert.Equal(System.Windows.Visibility.Visible, detail.Visibility);
                    }
                    else
                    {
                        // o seletor de libs do Remover fica escondido ate a leitura dos modelos
                        var pick = (System.Windows.Controls.ComboBox)type.GetField("_libPick", F)!.GetValue(w)!;
                        Assert.Equal(System.Windows.Visibility.Collapsed, pick.Visibility);
                    }
                    w.Close();
                }
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        try { Directory.Delete(dir, true); } catch (IOException) { }
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }
}
