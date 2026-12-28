using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DdlMonitor.Configuration;

namespace DdlMonitor.Svn;

public sealed record SvnChangedPath(string Action, string Path, bool IsCopy = false);

public sealed record SvnCommit(long Revision, string Author, DateTimeOffset Date, string Message, IReadOnlyList<SvnChangedPath> Paths)
{
    public int? Req => ReqExtractor.Extract(Message);
}

/// <summary>Pastas de versao (ex.: 379.48.2.30.74.150.100.21) tocadas por um commit de uma pasta monitorada.</summary>
public static class SvnVersionFolders
{
    private static readonly Regex VersionDir = new(@"^\d+(\.\d+){3,}([_-][A-Za-z0-9_-]+)?$", RegexOptions.CultureInvariant);

    public static bool IsVersionDirName(string name) => VersionDir.IsMatch(name);

    /// <summary>
    /// Se a pasta monitorada e ela mesma uma pasta de versao, e a unica. Senao (pasta acima das versoes), sao as subpastas
    /// de versao que o commit alterou (copias de pasta inteira, com copyfrom, nao contam).
    /// </summary>
    public static IReadOnlyList<string> Expand(string monitoredUrl, SvnCommit commit)
    {
        var baseUrl = monitoredUrl.Trim().TrimEnd('/');
        var name = baseUrl.Split('/').Last();
        if (IsVersionDirName(name)) return [baseUrl];

        var marker = "/" + name + "/";
        var found = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in commit.Paths)
        {
            if (p.IsCopy) continue;
            var i = p.Path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (i < 0) continue;
            var child = p.Path[(i + marker.Length)..].Split('/')[0];
            if (IsVersionDirName(child)) found.Add(child);
        }
        return found.Select(c => baseUrl + "/" + c).ToList();
    }
}

public sealed class SvnException(string message, Exception? inner = null) : Exception(message, inner);

public static class ReqExtractor
{
    private static readonly Regex Rx = new(@"Req\.?\s*:?\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Numero do req na mensagem do commit (com ou sem BOM no inicio); null se nao houver.</summary>
    public static int? Extract(string? message)
    {
        if (string.IsNullOrEmpty(message)) return null;
        var m = Rx.Match(message.TrimStart('\uFEFF', ' ', '\t', '\r', '\n'));
        return m.Success && int.TryParse(m.Groups[1].Value, out var n) ? n : null;
    }
}

public static class SvnLogParser
{
    /// <summary>Le a saida de <c>svn log --xml -v</c>. Saida vazia ou sem entradas = lista vazia.</summary>
    public static IReadOnlyList<SvnCommit> Parse(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return [];
        XDocument doc;
        try { doc = XDocument.Parse(xml.TrimStart('\uFEFF')); }
        catch (System.Xml.XmlException ex) { throw new SvnException("Saida do svn nao e um XML valido: " + ex.Message, ex); }

        var list = new List<SvnCommit>();
        foreach (var e in doc.Descendants("logentry"))
        {
            long.TryParse((string?)e.Attribute("revision"), out var rev);
            var date = DateTimeOffset.TryParse((string?)e.Element("date"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d) ? d : default;
            var paths = e.Element("paths")?.Elements("path")
                .Select(p => new SvnChangedPath((string?)p.Attribute("action") ?? "", p.Value, p.Attribute("copyfrom-path") is not null)).ToList() ?? [];
            var msg = ((string?)e.Element("msg") ?? "").TrimStart('\uFEFF').Trim();
            list.Add(new SvnCommit(rev, (string?)e.Element("author") ?? "", date, msg, paths));
        }
        return list;
    }
}

public sealed record ProcessResult(int ExitCode, string Stdout, string Stderr);

public interface IProcessRunner
{
    Task<ProcessResult> RunAsync(string file, IReadOnlyList<string> args, CancellationToken ct);
}

public sealed class ProcessRunner : IProcessRunner
{
    public async Task<ProcessResult> RunAsync(string file, IReadOnlyList<string> args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi) ?? throw new SvnException($"Nao foi possivel iniciar '{file}'.");
            var outTask = p.StandardOutput.ReadToEndAsync(ct);
            var errTask = p.StandardError.ReadToEndAsync(ct);
            try { await p.WaitForExitAsync(ct); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
            return new ProcessResult(p.ExitCode, await outTask, await errTask);
        }
        catch (Win32Exception ex)
        {
            throw new SvnException($"Nao foi possivel executar '{file}' (svn.exe instalado e no PATH, ou informe Svn.Executable): {ex.Message}", ex);
        }
    }
}

public interface ISvnClient
{
    /// <summary>Commits da pasta depois de <paramref name="afterRevision"/> ou, sem ela, a partir de <paramref name="sinceDate"/>.</summary>
    Task<IReadOnlyList<SvnCommit>> GetCommitsAsync(string folderUrl, long? afterRevision, DateOnly sinceDate, CancellationToken ct);

    /// <summary>Commits da pasta cuja mensagem contem o req (svn log --search).</summary>
    Task<IReadOnlyList<SvnCommit>> FindReqAsync(string folderUrl, int req, CancellationToken ct);
}

public sealed class SvnCliClient(SvnOptions options, IProcessRunner runner) : ISvnClient
{
    public async Task<IReadOnlyList<SvnCommit>> GetCommitsAsync(string folderUrl, long? afterRevision, DateOnly sinceDate, CancellationToken ct)
    {
        var range = afterRevision is { } r
            ? $"{r + 1}:HEAD"
            : "{" + sinceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "}:HEAD";
        try
        {
            var commits = await LogAsync(folderUrl, ["-r", range], ct);
            return afterRevision is { } a ? commits.Where(c => c.Revision > a).ToList() : commits;
        }
        catch (SvnException ex) when (afterRevision is not null && ex.Message.Contains("E160006", StringComparison.Ordinal))
        {
            return []; // revisao seguinte ainda nao existe: nada novo
        }
    }

    public Task<IReadOnlyList<SvnCommit>> FindReqAsync(string folderUrl, int req, CancellationToken ct) =>
        LogAsync(folderUrl, ["--search", req.ToString(CultureInfo.InvariantCulture)], ct);

    private async Task<IReadOnlyList<SvnCommit>> LogAsync(string folderUrl, IEnumerable<string> extra, CancellationToken ct)
    {
        var args = new List<string> { "log", folderUrl };
        args.AddRange(extra);
        args.AddRange(["--xml", "-v", "--non-interactive"]);
        if (!string.IsNullOrWhiteSpace(options.Username))
        {
            args.AddRange(["--username", options.Username, "--no-auth-cache"]);
            if (!string.IsNullOrEmpty(options.Password)) args.AddRange(["--password", options.Password]);
        }

        var res = await runner.RunAsync(options.Executable, args, ct);
        if (res.ExitCode != 0)
            throw new SvnException($"svn log falhou em {folderUrl} (codigo {res.ExitCode}): {res.Stderr.Trim()}");
        return SvnLogParser.Parse(res.Stdout);
    }
}

/// <summary>
/// Guarda por alguns minutos o resultado do "svn log --search" de cada (pasta, req): a busca anda pelo historico inteiro da pasta e e a
/// parte lenta. Explicar e depois Gerar script do mesmo req (ou gerar de novo) passam a reaproveitar a resposta. So a busca por req e
/// guardada (a varredura de commits novos nunca); falha nao e guardada.
/// </summary>
public sealed class CachingSvnClient(ISvnClient inner, TimeSpan? ttl = null) : ISvnClient
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Folder, int Req), (DateTime At, IReadOnlyList<SvnCommit> Commits)> Cache = new();
    private readonly TimeSpan _ttl = ttl ?? TimeSpan.FromMinutes(5);

    public Task<IReadOnlyList<SvnCommit>> GetCommitsAsync(string folderUrl, long? afterRevision, DateOnly sinceDate, CancellationToken ct) =>
        inner.GetCommitsAsync(folderUrl, afterRevision, sinceDate, ct);

    public async Task<IReadOnlyList<SvnCommit>> FindReqAsync(string folderUrl, int req, CancellationToken ct)
    {
        var key = (folderUrl, req);
        if (Cache.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < _ttl) return hit.Commits;
        var commits = await inner.FindReqAsync(folderUrl, req, ct);
        Cache[key] = (DateTime.UtcNow, commits);
        return commits;
    }

    /// <summary>Esquece tudo o que foi guardado (testes, ou quando se quer forcar uma busca nova).</summary>
    public static void Clear() => Cache.Clear();
}
