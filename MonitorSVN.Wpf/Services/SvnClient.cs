namespace MonitorSVN.Services;

public sealed class SvnClient
{
    private readonly string _exe;
    private readonly TimeSpan _timeout;

    public SvnClient(string executable = "svn", TimeSpan? timeout = null)
    {
        _exe = string.IsNullOrWhiteSpace(executable) ? "svn" : executable;
        _timeout = timeout ?? TimeSpan.FromSeconds(120);
    }

    /// <summary>svn log -r N -v --xml: arquivos alterados por uma revisão.</summary>
    public async Task<string> RevisionPathsAsync(string baseUrl, string revision, CancellationToken ct)
    {
        var args = new[] { "log", "-r", revision, "-v", "--xml", "--non-interactive", baseUrl.Trim().TrimEnd('/') };
        var (code, output, error) = await ProcessRunner.RunAsync(_exe, args, _timeout, ct);
        if (code != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? $"svn terminou com codigo {code}." : error.Trim());
        return output;
    }

    /// <summary>
    /// Caminho do diretorio dentro do repositorio ("svn info --show-item relative-url"), como "/Plugin-Reforma/".
    /// O svn log traz os caminhos a partir da raiz do repositorio: se a URL ja e a raiz de um repositorio proprio, o
    /// caminho informado ("/Plugin-Reforma/") nao aparece no log e nenhum commit seria reconhecido.
    /// </summary>
    public async Task<string> RepoPathAsync(string baseUrl, string dir, CancellationToken ct)
    {
        var url = baseUrl.Trim().TrimEnd('/') + dir;
        var args = new[] { "info", "--show-item", "relative-url", "--non-interactive", url };
        var (code, output, error) = await ProcessRunner.RunAsync(_exe, args, _timeout, ct);
        if (code != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? $"svn terminou com codigo {code}." : error.Trim());
        return SvnLogParser.NormalizeRepoPath(output);
    }

    /// <summary>
    /// svn log -r N:HEAD -v -q --xml: tudo a partir da revisao N (inclusive). Independe do relogio do PC e do fuso
    /// do servidor, e nao precisa de teto de dias.
    /// </summary>
    public async Task<string> LogFromRevisionAsync(string baseUrl, string dir, long revision, CancellationToken ct)
    {
        var url = baseUrl.Trim().TrimEnd('/') + dir;
        var args = new[]
        {
            "log", "-r", revision + ":HEAD",
            "-v", "-q", "--xml", "--non-interactive", url
        };

        var (code, output, error) = await ProcessRunner.RunAsync(_exe, args, _timeout, ct);
        if (code != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? $"svn terminou com codigo {code}." : error.Trim());
        return output;
    }

    /// <summary>svn log -r {AAAA-MM-DD}:HEAD -v -q --xml --non-interactive URL</summary>
    public async Task<string> LogAsync(string baseUrl, string dir, DateOnly day, CancellationToken ct)
    {
        var url = baseUrl.Trim().TrimEnd('/') + dir;
        var args = new[]
        {
            "log", "-r", "{" + day.ToString("yyyy-MM-dd") + "}:HEAD",
            "-v", "-q", "--xml", "--non-interactive", url
        };

        var (code, output, error) = await ProcessRunner.RunAsync(_exe, args, _timeout, ct);
        if (code != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? $"svn terminou com codigo {code}." : error.Trim());
        return output;
    }
}
