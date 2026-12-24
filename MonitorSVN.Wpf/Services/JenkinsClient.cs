using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace MonitorSVN.Services;

/// <summary>Em que ponto esta o build disparado, segundo o proprio Jenkins.</summary>
public enum JenkinsPhase { Unknown, Queued, Running, Finished, Cancelled }

/// <param name="Number">Numero do build (conhecido quando saiu da fila).</param>
/// <param name="Result">SUCCESS, FAILURE, ABORTED, UNSTABLE... (so em Finished).</param>
/// <param name="Why">Motivo de estar na fila (so em Queued).</param>
public sealed record JenkinsBuildState(JenkinsPhase Phase, int? Number = null, string? Result = null, string? Why = null);

/// <summary>
/// Acesso ao Jenkins pela API HTTP (usuario + senha, via HTTP Basic). Substitui o jenkins-cli.jar (Java)
/// e o disparo abrindo o navegador do app Delphi.
/// </summary>
public sealed class JenkinsClient : IDisposable
{
    private readonly HttpClient _http;

    public JenkinsClient(string baseUrl, string user, string password, HttpMessageHandler? handler = null)
    {
        _http = new HttpClient(handler ?? new HttpClientHandler())
        {
            BaseAddress = new Uri(baseUrl.Trim().TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(30)
        };
        if (!string.IsNullOrEmpty(user))
        {
            var raw = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}"));
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", raw);
        }
    }

    /// <summary>
    /// Endereco da pagina do job de uma versao (o job tem o mesmo nome da versao), para abrir no navegador.
    /// Retorna null se a URL do Jenkins nao for um http/https valido ou a versao estiver vazia.
    /// </summary>
    public static Uri? JobUrl(string jenkinsUrl, string version)
    {
        if (string.IsNullOrWhiteSpace(version)) return null;
        if (!Uri.TryCreate(jenkinsUrl?.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var baseUri)) return null;
        if (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps) return null;
        return new Uri(baseUri, $"job/{Uri.EscapeDataString(version.Trim())}/");
    }

    /// <summary>Pagina do build exato (".../job/versao/12/") quando o numero e conhecido; senao a do job.</summary>
    public static Uri? BuildUrl(string jenkinsUrl, string version, int? buildNumber)
    {
        var job = JobUrl(jenkinsUrl, version);
        return job is null || buildNumber is not { } n ? job : new Uri(job, $"{n}/");
    }

    /// <summary>
    /// true quando as credenciais iriam por HTTP puro para outra maquina (qualquer um na rede le a senha).
    /// Loopback (localhost, 127.0.0.1, ::1) e HTTPS sao considerados seguros.
    /// </summary>
    public static bool SendsCredentialsInsecurely(string baseUrl, string user)
    {
        if (string.IsNullOrEmpty(user)) return false;
        if (!Uri.TryCreate(baseUrl?.Trim(), UriKind.Absolute, out var uri)) return false;
        return uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback;
    }

    /// <summary>Teste de conexao: GET na API raiz. Devolve o codigo HTTP (200 = ok e credenciais aceitas; 401/403 = recusado).</summary>
    public async Task<HttpStatusCode> PingAsync(CancellationToken ct)
    {
        using var response = await _http.GetAsync("api/json?tree=mode", ct);
        return response.StatusCode;
    }

    /// <summary>Nomes de todos os jobs da raiz do Jenkins (somente leitura).</summary>
    public async Task<IReadOnlyList<string>> ListJobNamesAsync(CancellationToken ct)
    {
        using var response = await _http.GetAsync("api/json?tree=jobs[name]", ct);
        response.EnsureSuccessStatusCode();
        using var doc = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var names = new List<string>();
        if (doc.RootElement.TryGetProperty("jobs", out var jobs))
            foreach (var j in jobs.EnumerateArray())
                if (j.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } s) names.Add(s);
        return names;
    }

    public async Task<bool> JobExistsAsync(string name, CancellationToken ct)
    {
        using var response = await _http.GetAsync($"job/{Uri.EscapeDataString(name)}/api/json", ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return false;
        response.EnsureSuccessStatusCode();
        return true;
    }

    public Task<string> GetJobConfigAsync(string name, CancellationToken ct) =>
        _http.GetStringAsync($"job/{Uri.EscapeDataString(name)}/config.xml", ct);

    /// <summary>Substitui o config.xml de um job existente (usado para atualizar o job-modelo).</summary>
    public async Task UpdateJobConfigAsync(string name, string configXml, CancellationToken ct)
    {
        using var response = await PostWithCrumbAsync($"job/{Uri.EscapeDataString(name)}/config.xml",
            () => new StringContent(configXml, Encoding.UTF8, "application/xml"), ct);
        response.EnsureSuccessStatusCode();
    }

    public async Task CreateJobAsync(string name, string configXml, CancellationToken ct)
    {
        using var response = await PostWithCrumbAsync($"createItem?name={Uri.EscapeDataString(name)}",
            () => new StringContent(configXml, Encoding.UTF8, "application/xml"), ct);
        response.EnsureSuccessStatusCode();
    }

    private static readonly System.Text.RegularExpressions.Regex QueueItemUrl =
        new(@"/queue/item/(\d+)", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// Dispara o build usando o modelo de URL configurado (ex.: .../job/%token%/build?token=%token%).
    /// Retorna o numero do item na fila (cabecalho Location da resposta), ou null se o Jenkins nao informou.
    /// </summary>
    public async Task<long?> TriggerBuildAsync(string urlTemplate, string version, CancellationToken ct)
    {
        var url = urlTemplate.Replace("%token%", Uri.EscapeDataString(version));
        using var response = await PostWithCrumbAsync(url, () => new StringContent(""), ct);
        response.EnsureSuccessStatusCode();

        var location = response.Headers.Location?.ToString();
        var m = location is null ? null : QueueItemUrl.Match(location);
        return m is { Success: true } && long.TryParse(m.Groups[1].Value, out var id) ? id : null;
    }

    /// <summary>
    /// Pergunta ao Jenkins o que aconteceu com o build disparado: primeiro pelo item da fila (descobre o numero do
    /// build), depois pelo proprio build. Unknown quando nao ha como saber (sem item na fila, ou ele ja expirou).
    /// </summary>
    public async Task<JenkinsBuildState> GetBuildStateAsync(string name, long? queueItemId, int? buildNumber, CancellationToken ct)
    {
        if (buildNumber is null)
        {
            if (queueItemId is null) return new(JenkinsPhase.Unknown);
            using var response = await _http.GetAsync($"queue/item/{queueItemId}/api/json", ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return new(JenkinsPhase.Unknown);
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            if (root.TryGetProperty("cancelled", out var cancelled) && cancelled.ValueKind == JsonValueKind.True)
                return new(JenkinsPhase.Cancelled);
            if (root.TryGetProperty("executable", out var exe) && exe.ValueKind == JsonValueKind.Object &&
                exe.TryGetProperty("number", out var number))
            {
                buildNumber = number.GetInt32();
            }
            else
            {
                var why = root.TryGetProperty("why", out var w) && w.ValueKind == JsonValueKind.String ? w.GetString() : null;
                return new(JenkinsPhase.Queued, Why: why);
            }
        }

        using var buildResponse = await _http.GetAsync(
            $"job/{Uri.EscapeDataString(name)}/{buildNumber}/api/json?tree=building,result", ct);
        if (buildResponse.StatusCode == HttpStatusCode.NotFound) return new(JenkinsPhase.Unknown, buildNumber);
        buildResponse.EnsureSuccessStatusCode();
        using var build = JsonDocument.Parse(await buildResponse.Content.ReadAsStringAsync(ct));
        var b = build.RootElement;
        var building = b.TryGetProperty("building", out var on) && on.ValueKind == JsonValueKind.True;
        var result = b.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
        return building || result is null
            ? new(JenkinsPhase.Running, buildNumber)
            : new(JenkinsPhase.Finished, buildNumber, result);
    }

    /// <summary>
    /// Aborta o que o job da versao esta fazendo: tira o item da fila e manda parar os builds em execucao.
    /// Retorna true se havia algo para abortar (false tambem quando o job nao existe).
    /// </summary>
    public async Task<bool> AbortBuildAsync(string name, CancellationToken ct)
    {
        var job = $"job/{Uri.EscapeDataString(name)}";
        var aborted = false;

        using (var response = await _http.GetAsync($"{job}/api/json?tree=inQueue,queueItem[id]", ct))
        {
            if (response.StatusCode == HttpStatusCode.NotFound) return false;
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            if (root.TryGetProperty("inQueue", out var inQueue) && inQueue.ValueKind == JsonValueKind.True &&
                root.TryGetProperty("queueItem", out var item) && item.ValueKind == JsonValueKind.Object &&
                item.TryGetProperty("id", out var id))
            {
                await PostAsync($"queue/cancelItem?id={id.GetInt64()}", ct);
                aborted = true;
            }
        }

        var running = new List<int>();
        using (var response = await _http.GetAsync($"{job}/api/json?tree=builds[number,building]{{0,10}}", ct))
        {
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.TryGetProperty("builds", out var builds))
                foreach (var b in builds.EnumerateArray())
                    if (b.TryGetProperty("building", out var on) && on.ValueKind == JsonValueKind.True)
                        running.Add(b.GetProperty("number").GetInt32());
        }

        foreach (var number in running)
        {
            await PostAsync($"{job}/{number}/stop", ct);
            aborted = true;
        }
        return aborted;
    }

    private const int ConsoleTailBytes = 16000;

    /// <summary>
    /// Fim do console do build (ultimos ~16 KB), sem baixar o log inteiro: o primeiro pedido, com um inicio alem
    /// do fim, so devolve o tamanho (X-Text-Size); o segundo traz o final. Null se o Jenkins nao informar.
    /// </summary>
    public async Task<string?> GetConsoleTailAsync(string name, int buildNumber, CancellationToken ct)
    {
        var path = $"job/{Uri.EscapeDataString(name)}/{buildNumber}/logText/progressiveText";
        using (var probe = await _http.GetAsync($"{path}?start=999999999999", ct))
        {
            if (!probe.IsSuccessStatusCode) return null;
            if (!probe.Headers.TryGetValues("X-Text-Size", out var values) || !long.TryParse(values.FirstOrDefault(), out var size))
                return null;
            var start = Math.Max(0, size - ConsoleTailBytes);
            using var tail = await _http.GetAsync($"{path}?start={start}", ct);
            if (!tail.IsSuccessStatusCode) return null;
            return await tail.Content.ReadAsStringAsync(ct);
        }
    }

    private static readonly System.Text.RegularExpressions.Regex FatalLine =
        new(@"\bFatal\b", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex ErrorLine =
        new(@"\b(error|exception|failed|erro)\b", System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>
    /// Motivo da falha a partir do fim do console, em uma linha: a primeira linha "Fatal" (compilador Delphi),
    /// senao a ultima que cita erro ou falha, senao as ultimas linhas. Vazio se nao houver texto.
    /// </summary>
    public static string ErrorFromConsole(string? console)
    {
        var lines = (console ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("Finished:", StringComparison.OrdinalIgnoreCase)).ToList();
        if (lines.Count == 0) return "";
        var pick = lines.FirstOrDefault(l => FatalLine.IsMatch(l))
                   ?? lines.LastOrDefault(l => ErrorLine.IsMatch(l))
                   ?? string.Join(" ", lines.TakeLast(2));
        return AlertTemplate.ErrorText(pick);
    }

    private async Task PostAsync(string url, CancellationToken ct)
    {
        using var response = await PostWithCrumbAsync(url, () => new StringContent(""), ct);
        response.EnsureSuccessStatusCode();
    }

    // crumb em uso: valido por pouco tempo e refeito se o Jenkins o recusar (HTTP 403)
    private (string Field, string Value)? _crumb;
    private DateTime _crumbAt;
    private static readonly TimeSpan CrumbLife = TimeSpan.FromMinutes(5);

    /// <summary>
    /// POST com o crumb. O crumb e guardado por alguns minutos (evita um GET extra em cada POST); se o Jenkins
    /// responder 403 com um crumb guardado, pede outro e repete a chamada uma unica vez.
    /// </summary>
    private async Task<HttpResponseMessage> PostWithCrumbAsync(string url, Func<HttpContent> content, CancellationToken ct)
    {
        var cached = _crumb is not null && DateTime.UtcNow - _crumbAt < CrumbLife;
        var response = await SendPostAsync(url, content, ct, forceNew: false);
        if (response.StatusCode == HttpStatusCode.Forbidden && cached)
        {
            response.Dispose();
            response = await SendPostAsync(url, content, ct, forceNew: true);
        }
        return response;
    }

    private async Task<HttpResponseMessage> SendPostAsync(string url, Func<HttpContent> content, CancellationToken ct, bool forceNew)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content() };
        await AddCrumbAsync(request, ct, forceNew);
        return await _http.SendAsync(request, ct);
    }

    /// <summary>Jenkins com protecao CSRF exige o "crumb". Se o servidor nao usa, segue sem ele.</summary>
    private async Task AddCrumbAsync(HttpRequestMessage request, CancellationToken ct, bool forceNew = false)
    {
        if (forceNew || _crumb is null || DateTime.UtcNow - _crumbAt >= CrumbLife)
        {
            _crumb = null;
            try
            {
                using var response = await _http.GetAsync("crumbIssuer/api/json", ct);
                if (!response.IsSuccessStatusCode) return;

                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                var field = doc.RootElement.GetProperty("crumbRequestField").GetString();
                var crumb = doc.RootElement.GetProperty("crumb").GetString();
                if (string.IsNullOrEmpty(field) || string.IsNullOrEmpty(crumb)) return;
                _crumb = (field, crumb);
                _crumbAt = DateTime.UtcNow;
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException)
            {
                return;   // sem crumb: a requisicao segue e o servidor decide
            }
        }
        if (_crumb is { } c) request.Headers.TryAddWithoutValidation(c.Field, c.Value);
    }

    public void Dispose() => _http.Dispose();
}
