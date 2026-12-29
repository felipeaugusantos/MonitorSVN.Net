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

    /// <summary>
    /// Consulta livre (tela Consulta SVN): uma revisao exata, ou os commits mais novos desde <paramref name="since"/>,
    /// do mais novo para o mais antigo, ate <paramref name="limit"/>, opcionalmente filtrados por texto
    /// (--search: mensagem, autor e caminhos). Traz a mensagem do commit (sem -q) e os caminhos (-v).
    /// </summary>
    public async Task<string> QueryLogAsync(string baseUrl, string dir, long? revision, string? search, DateOnly since,
        int limit, CancellationToken ct, DateOnly? until = null, long? revisionTo = null)
    {
        var url = baseUrl.Trim().TrimEnd('/') + dir;
        var args = new List<string> { "log" };
        if (revision is { } r)
        {
            // faixa de revisoes (rev:A-B): do mais novo para o mais antigo, com limite; uma so: aquela revisao
            if (revisionTo is { } t && t != r) { args.Add("-r"); args.Add($"{t}:{r}"); args.Add("-l"); args.Add(limit.ToString()); }
            else { args.Add("-r"); args.Add(r.ToString()); }
            if (!string.IsNullOrWhiteSpace(search)) args.Add("--search=" + search.Trim());
        }
        else
        {
            // "ate" inclusivo: o SVN le {data} como o comeco do dia, entao o limite superior e o dia seguinte
            args.Add("-r"); args.Add((until is { } u ? "{" + u.AddDays(1).ToString("yyyy-MM-dd") + "}" : "HEAD") + ":{" + since.ToString("yyyy-MM-dd") + "}");
            args.Add("-l"); args.Add(limit.ToString());
            if (!string.IsNullOrWhiteSpace(search)) args.Add("--search=" + search.Trim());
        }
        args.AddRange(new[] { "-v", "--xml", "--non-interactive", url });

        var (code, output, error) = await ProcessRunner.RunAsync(_exe, args, _timeout, ct);
        if (code != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? $"svn terminou com codigo {code}." : error.Trim());
        return output;
    }

    /// <summary>svn diff -c REVISAO URL: o que o commit mudou (so leitura). A URL e a base configurada, que cobre os diretorios monitorados.</summary>
    public Task<string> DiffAsync(string baseUrl, long revision, CancellationToken ct) =>
        RunDiffAsync(new[] { "diff", "-c", revision.ToString(), "--non-interactive", baseUrl.Trim().TrimEnd('/') }, ct);

    /// <summary>svn diff -r DE:ATE URL: tudo o que mudou depois da revisao DE ate a ATE, inclusive (so leitura).</summary>
    public Task<string> DiffRangeAsync(string baseUrl, long from, long to, CancellationToken ct) =>
        RunDiffAsync(new[] { "diff", "-r", $"{Math.Min(from, to)}:{Math.Max(from, to)}", "--non-interactive", baseUrl.Trim().TrimEnd('/') }, ct);

    /// <summary>svn diff -c REVISAO de um arquivo so (so leitura). Arquivo apagado: olha a revisao anterior, onde ele ainda existia.</summary>
    public Task<string> DiffFileAsync(string baseUrl, long revision, string path, string action, CancellationToken ct) =>
        RunDiffAsync(new[] { "diff", "-c", revision.ToString(), "--non-interactive",
            ConsultaView.RepoUrl(baseUrl, path) + "@" + (action == "D" ? revision - 1 : revision) }, ct);

    private async Task<string> RunDiffAsync(string[] args, CancellationToken ct)
    {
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
