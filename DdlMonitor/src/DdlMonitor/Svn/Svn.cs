using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DdlMonitor.Configuration;

namespace DdlMonitor.Svn;

public sealed record SvnChangedPath(string Action, string Path);

public sealed record SvnCommit(long Revision, string Author, DateTimeOffset Date, string Message, IReadOnlyList<SvnChangedPath> Paths)
{
    public int? Req => ReqExtractor.Extract(Message);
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
                .Select(p => new SvnChangedPath((string?)p.Attribute("action") ?? "", p.Value)).ToList() ?? [];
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
