using System.Net;
using System.Net.Http;
using MonitorSVN.Models;
using MySqlConnector;

namespace MonitorSVN.Services;

public sealed record ConnectionTestResult(bool Ok, string Message)
{
    public static ConnectionTestResult Pass(string message) => new(true, message);
    public static ConnectionTestResult Fail(string message) => new(false, message);
}

/// <summary>"Testar conexao" da tela de configuracoes: SVN, Jenkins, pastas, MySQL e Diario. So le; nunca altera nada.</summary>
public static class ConnectionTester
{
    private static readonly TimeSpan SvnTimeout = TimeSpan.FromSeconds(25);

    private static string FirstLine(string? text) =>
        (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "sem detalhe";

    public static async Task<ConnectionTestResult> TestSvnAsync(AppSettings s, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(s.SvnUrl)) return ConnectionTestResult.Fail("Informe a URL do repositório SVN.");
        var exe = string.IsNullOrWhiteSpace(s.SvnExecutable) ? "svn" : s.SvnExecutable;
        async Task<(bool Ok, string Error)> Probe(string url)
        {
            try
            {
                var (code, _, err) = await ProcessRunner.RunAsync(exe, ["info", "--show-item", "revision", "--non-interactive", url], SvnTimeout, ct);
                return code == 0 ? (true, "") : (false, FirstLine(err));
            }
            catch (InvalidOperationException ex) { return (false, ex.Message); }
            catch (TimeoutException) { return (false, "sem resposta (tempo esgotado)"); }
        }

        var root = await Probe(s.SvnUrl.Trim().TrimEnd('/'));
        if (!root.Ok) return ConnectionTestResult.Fail("Repositório inacessível: " + root.Error);
        if (s.Directories.Count == 0) return ConnectionTestResult.Pass("Repositório acessível. Nenhum diretório configurado ainda.");

        var urls = DdlWatch.FolderUrls(s);
        var probes = await Task.WhenAll(urls.Select(async u => (Url: u, Result: await Probe(u))));
        var bad = probes.Where(p => !p.Result.Ok).ToList();
        return bad.Count == 0
            ? ConnectionTestResult.Pass($"Repositório acessível e {urls.Count} diretório(s) encontrados.")
            : ConnectionTestResult.Fail($"Repositório acessível, mas {bad.Count} de {urls.Count} diretório(s) falharam: " +
                string.Join("; ", bad.Take(3).Select(b => $"{b.Url.TrimEnd('/').Split('/').Last()} ({b.Result.Error})")) + (bad.Count > 3 ? "…" : ""));
    }

    public static async Task<ConnectionTestResult> TestJenkinsAsync(AppSettings s, CancellationToken ct, HttpMessageHandler? handler = null)
    {
        var url = (s.JenkinsUrl ?? "").Trim();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return ConnectionTestResult.Fail("Informe a URL raiz do Jenkins (http:// ou https://).");
        try
        {
            using var client = new JenkinsClient(url, s.JenkinsUser, s.Password, handler);
            var status = await client.PingAsync(ct);
            var warn = JenkinsClient.SendsCredentialsInsecurely(url, s.JenkinsUser) ? " Atenção: HTTP sem criptografia, a senha trafega legível." : "";
            return status switch
            {
                HttpStatusCode.OK => ConnectionTestResult.Pass("Jenkins respondeu e aceitou o usuário." + warn),
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                    ConnectionTestResult.Fail($"Jenkins recusou o acesso ({(int)status}). Confira o usuário e use o token de API no lugar da senha."),
                HttpStatusCode.NotFound => ConnectionTestResult.Fail("Endereço não é a raiz de um Jenkins (404). Confira a URL raiz."),
                _ => ConnectionTestResult.Fail($"Jenkins respondeu {(int)status} {status}.")
            };
        }
        catch (HttpRequestException ex) { return ConnectionTestResult.Fail("Não foi possível conectar: " + (ex.InnerException?.Message ?? ex.Message)); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return ConnectionTestResult.Fail("Jenkins não respondeu (tempo esgotado)."); }
    }

    public static ConnectionTestResult TestFolder(string label, string? path, bool required)
    {
        if (string.IsNullOrWhiteSpace(path))
            return required ? ConnectionTestResult.Fail($"{label}: não informada.") : ConnectionTestResult.Pass($"{label}: desligada (vazia).");
        try { return Directory.Exists(path.Trim()) ? ConnectionTestResult.Pass($"{label}: acessível.") : ConnectionTestResult.Fail($"{label}: não encontrada ({path.Trim()})."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { return ConnectionTestResult.Fail($"{label}: {ex.Message}"); }
    }

    public static async Task<ConnectionTestResult> TestMySqlAsync(AppSettings s, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(s.MySqlHost) || string.IsNullOrWhiteSpace(s.MySqlUser))
            return ConnectionTestResult.Fail("MySQL não configurado (host e usuário). Configure em Consultas → Scripts a rodar.");
        try
        {
            var dbs = await MySqlSchema.ListDatabasesAsync(s.MySqlHost, s.MySqlPort, s.MySqlUser, s.MySqlPassword, ct);
            var models = dbs.Count(d => d.StartsWith("BANCO_AUTCOM_", StringComparison.OrdinalIgnoreCase));
            return ConnectionTestResult.Pass($"MySQL {s.MySqlHost.Trim()}:{s.MySqlPort} conectado: {dbs.Count} banco(s), {models} modelo(s) BANCO_AUTCOM_*.");
        }
        catch (MySqlException ex) { return ConnectionTestResult.Fail("MySQL: " + ex.Message); }
    }

    public static async Task<ConnectionTestResult> TestDiarioAsync(AppSettings s, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(s.DiarioHost) || string.IsNullOrWhiteSpace(s.DiarioUser))
            return ConnectionTestResult.Fail("Diário não configurado (host e usuário). Configure em Consultas → Scripts a rodar.");
        try
        {
            await using var conn = new MySqlConnection(MySqlSchema.ConnectionStringFor(s.DiarioHost, s.DiarioPort, s.DiarioUser, s.DiarioPassword, s.DiarioDatabase.Trim()));
            await conn.OpenAsync(ct);
            var missing = new List<string>();
            foreach (var table in new[] { "scrger", "scrcam", "movalt" })
            {
                try
                {
                    await using var cmd = new MySqlCommand($"SELECT 1 FROM {table} LIMIT 1", conn);
                    await cmd.ExecuteScalarAsync(ct);
                }
                catch (MySqlException) { missing.Add(table); }
            }
            return missing.Count == 0
                ? ConnectionTestResult.Pass($"Diário {s.DiarioHost.Trim()}:{s.DiarioPort} conectado, com leitura em scrger, scrcam e movalt.")
                : ConnectionTestResult.Fail($"Diário conectado, mas sem permissão de leitura em: {string.Join(", ", missing)}. Peça SELECT nessas tabelas.");
        }
        catch (MySqlException ex) { return ConnectionTestResult.Fail("Diário: " + ex.Message); }
    }
}
