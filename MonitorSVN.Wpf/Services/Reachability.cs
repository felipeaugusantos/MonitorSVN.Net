namespace MonitorSVN.Services;

/// <summary>
/// Pergunta se pastas existem sem prender quem chamou: com o servidor de arquivos fora do ar, Directory.Exists
/// demora muito para responder e, na thread da tela, congela a janela.
/// </summary>
public static class Reachability
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(20);

    /// <summary>As pastas que responderam que existem dentro do tempo, na ordem recebida.</summary>
    public static async Task<List<string>> ExistingAsync(IEnumerable<string> folders, TimeSpan timeout,
        Func<string, bool>? exists = null, CancellationToken ct = default)
    {
        var check = exists ?? Directory.Exists;
        var probes = folders.Select(f => (Folder: f, Task: Task.Run(() => check(f)))).ToList();
        var all = Task.WhenAll(probes.Select(p => p.Task));
        try { await all.WaitAsync(timeout, ct); }
        catch (TimeoutException) { }   // quem nao respondeu fica de fora
        return probes.Where(p => p.Task.IsCompletedSuccessfully && p.Task.Result).Select(p => p.Folder).ToList();
    }
}
