using System.Collections.ObjectModel;
using MonitorSVN.Models;
using MonitorSVN.Services;

namespace MonitorSVN.Tests;

/// <summary>Build novo da versao: a coluna Fechamento (Local e Cloud) volta a ficar limpa.</summary>
public class ClosingForgetTests
{
    private static string MakeProject(string root, string name, string bat, params string[] files)
    {
        var project = Path.Combine(root, name);
        Directory.CreateDirectory(Path.Combine(project, "comandosCMD"));
        File.WriteAllText(Path.Combine(project, "comandosCMD", ClosingService.BatFileName), bat);
        foreach (var f in files) File.WriteAllBytes(Path.Combine(project, f), new byte[10]);
        return project;
    }

    private static async Task WaitAsync(ClosingService service, string project)
    {
        for (var i = 0; i < 400 && service.IsActive(project); i++) await Task.Delay(50);
        Assert.False(service.IsActive(project));
    }

    [Fact]
    public async Task Forget_clears_a_finished_closing_so_the_column_goes_blank()
    {
        using var dir = new TempFolder();
        var project = MakeProject(dir.Path, "379.1", "@echo off\r\ndel /q \"%~dp0..\\*.exe\"\r\nexit /b 0\r\n", "a.exe");
        var service = new ClosingService(dir.Path);
        Assert.Null(service.Enqueue(project));
        await WaitAsync(service, project);
        Assert.StartsWith("Concluído", service.ProgressText(project));

        Assert.True(service.Forget(project));

        Assert.Equal("", service.ProgressText(project));
        Assert.Null(service.JobFor(project));
        Assert.False(service.Forget(project));   // ja limpo
    }

    [Fact]
    public async Task Forget_clears_a_failed_closing_too_and_allows_a_new_one()
    {
        using var dir = new TempFolder();
        var project = MakeProject(dir.Path, "379.1", "@echo off\r\nexit /b 0\r\n", "a.exe");   // nao compacta nada: Erro
        var service = new ClosingService(dir.Path);
        Assert.Null(service.Enqueue(project));
        await WaitAsync(service, project);
        Assert.StartsWith("Erro", service.ProgressText(project));

        Assert.True(service.Forget(project));
        Assert.Equal("", service.ProgressText(project));
        Assert.Null(service.Enqueue(project));   // novo fechamento enfileira normalmente
        await WaitAsync(service, project);
    }

    [Fact]
    public async Task Forget_never_touches_a_closing_that_is_running()
    {
        using var dir = new TempFolder();
        var project = MakeProject(dir.Path, "379.1", "@echo off\r\nping -n 60 127.0.0.1 > nul\r\n", "a.exe");
        var service = new ClosingService(dir.Path);
        Assert.Null(service.Enqueue(project));
        try
        {
            Assert.False(service.Forget(project));
            Assert.True(service.IsActive(project));
        }
        finally
        {
            service.Cancel(project);
            await WaitAsync(service, project);
        }
    }

    [Fact]
    public async Task Triggering_a_build_raises_the_event_and_re_arms_the_automatic_closing()
    {
        var root = Path.Combine(Path.GetTempPath(), "msvn-forget-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "379.1"));
        try
        {
            var entry = new LogEntry
            {
                Revision = "1", Author = "ana", Version = "379.1", Timestamp = DateTime.Now,
                Status = BuildStatus.Pending, AutoClosed = true
            };
            var service = new MonitorService(new ObservableCollection<LogEntry> { entry }, () => new JenkinsClient("http://jenkins.test/", "", "", new FakeJenkins()));
            LogEntry? raised = null;
            service.BuildTriggered += e => raised = e;
            var settings = new AppSettings { GenerationRoot = root, BuildUrlTemplate = "http://jenkins.test/job/%token%/build?token=%token%" };

            var messages = await service.TriggerPendingAsync(settings, null, CancellationToken.None);
            Assert.True(messages.Count == 0, string.Join(" | ", messages));

            Assert.Same(entry, raised);
            Assert.False(entry.AutoClosed);
            Assert.Equal(BuildStatus.InProgress, entry.Status);
        }
        finally { Directory.Delete(root, true); }
    }
}
