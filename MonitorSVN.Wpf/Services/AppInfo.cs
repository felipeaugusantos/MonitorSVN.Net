using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;

namespace MonitorSVN.Services;

/// <summary>Identidade do app: nome, versao, executavel e verificacao de versao nova numa pasta de atualizacao.</summary>
public static class AppInfo
{
    public const string Name = "Monitor SVN";
    public const string Developer = "Felipe Santos";
    public const string ExeName = "MonitorSVN.exe";

    /// <summary>"1.0.20261224.1108" (sem o sufixo "+hash" do compilador).</summary>
    public static string Version
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0.0";
            var plus = v.IndexOf('+');
            return plus >= 0 ? v[..plus] : v;
        }
    }

    public static string ExePath => Environment.ProcessPath ?? "";

    public static DateTime? BuiltAt => File.Exists(ExePath) ? File.GetLastWriteTime(ExePath) : null;

    public static async Task<string> Sha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
    }

    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        var plus = t.IndexOf('+');
        if (plus >= 0) t = t[..plus];
        return System.Version.TryParse(t, out var v) ? v : null;
    }

    /// <summary>
    /// Versao do MonitorSVN.exe que esta na pasta de atualizacao, se for mais nova que <paramref name="current"/>; senao nulo.
    /// So le a versao do arquivo (nunca copia nem executa). Pasta de rede lenta ou fora do ar: devolve nulo depois do tempo limite.
    /// </summary>
    public static async Task<(Version Latest, string Path)?> FindNewerAsync(string? folder, string current, TimeSpan timeout, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(folder) || ParseVersion(current) is not { } cur) return null;
        var path = System.IO.Path.Combine(folder.Trim(), ExeName);
        var probe = Task.Run(() =>
        {
            try
            {
                if (!File.Exists(path)) return ((Version, string)?)null;
                var v = ParseVersion(FileVersionInfo.GetVersionInfo(path).ProductVersion);
                return v is not null && v > cur ? (v, path) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        }, ct);
        var done = await Task.WhenAny(probe, Task.Delay(timeout, ct));
        return done == probe ? await probe : null;
    }
}
