using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using DdlMonitor.Configuration;
using DdlMonitor.Database;
using DdlMonitor.Parsing;
using MySqlConnector;

namespace DdlMonitor.Scripts;

/// <summary>Texto DDL de um req. <paramref name="Origin"/> diz de onde veio (arquivos ou Diario).</summary>
/// <summary>Trecho do DDL de um req. <paramref name="Version"/> e a versao do DDL do Diario (ex.: 379.48.02.30); nulo = vale para todas.</summary>
public sealed record DdlPart(string? Version, string Text);

/// <param name="Parts">Trechos por versao do DDL; nulo quando o texto nao tem versao (arquivos da pasta).</param>
/// <param name="Status">Situacao da alteracao no Diario quando ainda nao esta baixada (ex.: "em andamento"); nulo = baixada ou desconhecida.</param>
public sealed record DdlScript(int Req, string Text, string Origin, IReadOnlyList<DdlPart>? Parts = null, string? Status = null)
{
    /// <summary>
    /// Texto que vale para uma pasta: os trechos sem versao mais os da versao dela. <paramref name="keys"/> nulo = pasta de formato
    /// desconhecido: usa tudo (nao esconde nada por nao saber a versao).
    /// </summary>
    public string TextFor(IReadOnlyCollection<string>? keys)
    {
        if (Parts is null || keys is null) return Text;
        return string.Join("\n;\n", Parts
            .Where(p => p.Version is null || DdlVersionKeys.Matches(p.Version, keys))
            .Select(p => p.Text.Trim()).Where(t => t.Length > 0));
    }
}

/// <summary>
/// Liga a pasta do SVN a versao do DDL do Diario (scrger.SCR_VERSAO): 379.48.2.30.74.150.100.21 -> 379.48.02.30;
/// pasta de cliente 379.48.02.40_MENIL_11092024 -> 379.48.02.40 (linha) e 48.02.40.MENIL / 379.48.02.40.MENIL (cliente).
/// </summary>
public static class DdlVersionKeys
{
    private static readonly Regex Plain = new(@"^\d+(\.\d+){3,}$", RegexOptions.CultureInvariant);
    private static readonly Regex Client = new(@"^(?<v>\d+(\.\d+){3,})[_-](?<c>[A-Za-z][A-Za-z0-9]*)", RegexOptions.CultureInvariant);

    /// <summary>Versoes do DDL que valem para a pasta; null se o nome da pasta nao segue nenhum formato conhecido.</summary>
    public static IReadOnlyList<string>? For(string folderUrlOrName)
    {
        var name = folderUrlOrName.Trim().TrimEnd('/', '\\').Split('/', '\\').Last();
        string Line(string v) => string.Join(".", v.Split('.').Take(4).Select(int.Parse).Select((n, i) => i == 0 ? n.ToString() : n.ToString("00")));
        if (Plain.IsMatch(name)) return [Line(name)];
        var m = Client.Match(name);
        if (!m.Success) return null;
        var line = Line(m.Groups["v"].Value);
        var keys = new List<string> { line };
        foreach (var client in ClientNames.Spellings(m.Groups["c"].Value))
        {
            keys.Add(line.Substring(line.IndexOf('.') + 1) + "." + client);
            keys.Add(line + "." + client);
        }
        return keys;
    }

    /// <summary>Compara ignorando caixa e os sufixos .DESEN/.FECHA/.CONFE que o Diario usa no estado da versao.</summary>
    public static bool Matches(string ddlVersion, IEnumerable<string> keys)
    {
        var v = ddlVersion.Trim();
        foreach (var suffix in new[] { ".DESEN", ".FECHA", ".CONFE" })
            if (v.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) { v = v[..^suffix.Length]; break; }
        return keys.Any(k => k.Equals(v, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>Script (ou null se nao ha) e avisos de validacao que vao para o relatorio.</summary>
/// <param name="NoDdl">Uma fonte confiavel (o Diario) respondeu que o req nao tem DDL: nao e falta de cadastro.</param>
/// <param name="SourceFailed">Uma fonte falhou (rede, permissao): sem script nao quer dizer "nao tem", so "nao deu para ler".</param>
public sealed record DdlScriptResult(DdlScript? Script, IReadOnlyList<string> Warnings, bool NoDdl = false, bool SourceFailed = false)
{
    public static DdlScriptResult None { get; } = new(null, []);
}

public sealed class DdlSourceException(string message, Exception? inner = null) : Exception(message, inner);

public interface IDdlSource
{
    Task<DdlScriptResult> GetAsync(int req, CancellationToken ct);
}

public static class ScriptEncoding
{
    /// <summary>UTF-8 (com ou sem BOM) ou UTF-16 com BOM; sem isso, Latin1.</summary>
    public static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return new UTF8Encoding(false).GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
    }
}

/// <summary>Le <c>&lt;req&gt;.sql</c> e <c>&lt;req&gt;_&lt;sufixo&gt;.sql</c> da pasta de scripts (ignora arquivos que comecam com _).</summary>
public sealed class FolderDdlSource(string folder) : IDdlSource
{
    private static readonly Regex Convention = new(@"^\d+(?:_.+)?\.sql$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public Task<DdlScriptResult> GetAsync(int req, CancellationToken ct)
    {
        if (!Directory.Exists(folder)) return Task.FromResult(DdlScriptResult.None);

        var rx = new Regex($@"^{req}(?:_.+)?\.sql$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var files = Directory.EnumerateFiles(folder, "*.sql")
            .Where(f => { var n = Path.GetFileName(f); return !n.StartsWith('_') && rx.IsMatch(n); })
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (files.Count == 0) return Task.FromResult(DdlScriptResult.None);

        var warnings = new List<string>();
        var texts = new List<string>();
        var used = new List<string>();
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(f);
            string text;
            try { text = ScriptEncoding.Decode(File.ReadAllBytes(f)); }
            catch (IOException ex) { warnings.Add($"{name}: nao foi possivel ler ({ex.Message})."); continue; }

            if (string.IsNullOrWhiteSpace(text)) { warnings.Add($"{name}: arquivo vazio."); continue; }
            if (DdlParser.Parse(text).Count == 0) { warnings.Add($"{name}: nenhum comando reconhecivel (so comentarios?)."); continue; }
            texts.Add(text.TrimEnd());
            used.Add(name);
        }
        if (texts.Count == 0) return Task.FromResult(new DdlScriptResult(null, warnings));
        return Task.FromResult(new DdlScriptResult(new DdlScript(req, string.Join("\n;\n", texts), string.Join(", ", used)), warnings));
    }

    /// <summary>Arquivos .sql fora da convencao <c>&lt;req&gt;[_sufixo].sql</c> (os que comecam com _ sao ignorados).</summary>
    public IReadOnlyList<string> FolderWarnings()
    {
        if (!Directory.Exists(folder)) return [];
        return Directory.EnumerateFiles(folder, "*.sql").Select(Path.GetFileName).OfType<string>()
            .Where(n => !n.StartsWith('_') && !Convention.IsMatch(n))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .Select(n => $"{n}: nome fora da convencao <req>.sql ou <req>_<sufixo>.sql (ignorado).")
            .ToList();
    }
}

/// <summary>Cria a pasta de scripts, o LEIA-ME e o modelo, e gera <c>&lt;req&gt;.sql</c> a partir do modelo. Nunca sobrescreve.</summary>
public static class ScriptFolderInitializer
{
    public static void EnsureFolder(string folder)
    {
        Directory.CreateDirectory(folder);
        WriteIfMissing(Path.Combine(folder, "LEIA-ME.txt"), "Templates.LEIA-ME.txt");
        WriteIfMissing(Path.Combine(folder, "_modelo.sql"), "Templates._modelo.sql");
    }

    /// <summary>Cria <c>&lt;req&gt;.sql</c> com o cabecalho preenchido. Lanca IOException se ja existir.</summary>
    public static string CreateForReq(string folder, int req, string description, DateOnly date)
    {
        EnsureFolder(folder);
        var path = Path.Combine(folder, $"{req}.sql");
        if (File.Exists(path)) throw new IOException($"{path} ja existe.");
        var model = ScriptEncoding.Decode(File.ReadAllBytes(Path.Combine(folder, "_modelo.sql")));
        var text = model
            .Replace("{REQ}", req.ToString(CultureInfo.InvariantCulture))
            .Replace("{DESCRICAO}", description)
            .Replace("{DATA}", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    private static void WriteIfMissing(string path, string resource)
    {
        if (File.Exists(path)) return;
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"Recurso {resource} ausente.");
        using var r = new StreamReader(s, Encoding.UTF8);
        File.WriteAllText(path, r.ReadToEnd(), new UTF8Encoding(false));
    }
}

/// <summary>Linha de scrger/scrcam do Diario (dicionario de DDL).</summary>
public sealed record DiarioRow(int Req, string Table, int ScriptType, string Column, string? OldName, string Type, string Size,
    bool NotNull, string Default, bool AutoInc, bool PrimaryKey, int Op, string Version = "");

/// <summary>Monta o DDL de um req a partir das linhas do dicionario (mesma regra do gerador do Diario).</summary>
public static class DiarioDdlBuilder
{
    /// <summary>movalt.ALT_BAIALT: A aberta, N andamento, C corrigir, B baixada.</summary>
    public static string? StatusText(string? code) => (code ?? "").Trim().ToUpperInvariant() switch
    {
        "A" => "aberta",
        "N" => "em andamento",
        "C" => "a corrigir",
        _ => null   // B (baixada) ou desconhecido: nada a dizer
    };

    public const int OpNew = 100, OpEdit = 200, OpRename = 300, OpRemove = 400, ScriptCreate = 1;
    private static readonly HashSet<string> IntTypes = new(StringComparer.OrdinalIgnoreCase) { "TINYINT", "SMALLINT", "MEDIUMINT", "INT", "BIGINT" };

    public static string Definition(DiarioRow f)
    {
        var sb = new StringBuilder(f.Type.Trim());
        if (f.Size.Trim().Length > 0) sb.Append('(').Append(f.Size.Trim()).Append(')');
        if (f.NotNull) sb.Append(" NOT NULL");
        if (!f.AutoInc)
        {
            if (f.Default.Trim().Length > 0) sb.Append(" DEFAULT ").Append(f.Default.Trim());
            else if (!f.NotNull) sb.Append(" DEFAULT NULL");
        }
        else if (IntTypes.Contains(f.Type.Trim()))
        {
            sb.Append(" AUTO_INCREMENT");
            if (!f.PrimaryKey) sb.Append(" UNIQUE");
        }
        return sb.ToString();
    }

    /// <summary>Texto de ALT_SCRIPT/ALT_SCRAPO: o Diario guarda &lt;&lt;csq&gt;&gt; no lugar da quebra de linha. Vazio se so tem espaco.</summary>
    public static string FreeScript(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        return raw.Replace("<<csq>>", "\n").Trim();
    }

    /// <summary>Junta, na ordem do Diario: script antes do DDL, o DDL gerado e o script depois do DDL (os vazios saem).</summary>
    public static string Combine(IEnumerable<string> before, string ddl, IEnumerable<string> after) =>
        string.Join("\n;\n", before.Append(ddl).Concat(after).Select(t => t.Trim()).Where(t => t.Length > 0));

    /// <summary>Um trecho de DDL por versao do DDL (scrger.SCR_VERSAO), na ordem em que aparecem.</summary>
    public static List<DdlPart> BuildParts(IEnumerable<DiarioRow> rows) =>
        rows.GroupBy(r => r.Version.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => new DdlPart(g.Key.Length == 0 ? null : g.Key, Build(g)))
            .Where(p => p.Text.Length > 0).ToList();

    public static string Build(IEnumerable<DiarioRow> rows)
    {
        var sb = new StringBuilder();
        foreach (var g in rows.GroupBy(r => (r.Table, Create: r.ScriptType == ScriptCreate)))
        {
            if (g.Key.Create)
            {
                var cols = g.Where(r => r.Op != OpRemove).ToList();
                if (cols.Count == 0) continue;
                var lines = cols.Select(c => $"  {c.Column} {Definition(c)}").ToList();
                var pk = cols.Where(c => c.PrimaryKey).Select(c => c.Column).ToList();
                if (pk.Count > 0) lines.Add($"  PRIMARY KEY ({string.Join(",", pk)})");
                sb.Append($"CREATE TABLE {g.Key.Table}(\n{string.Join(",\n", lines)}\n) ENGINE=INNODB CHARSET=LATIN1;\n");
            }
            else
            {
                foreach (var f in g)
                {
                    var cmd = f.Op switch
                    {
                        OpNew => $"ALTER TABLE {f.Table} ADD {f.Column} {Definition(f)};",
                        OpRename when !string.IsNullOrWhiteSpace(f.OldName) => $"ALTER TABLE {f.Table} CHANGE {f.OldName} {f.Column} {Definition(f)};",
                        OpEdit => $"ALTER TABLE {f.Table} MODIFY {f.Column} {Definition(f)};",
                        OpRemove => $"ALTER TABLE {f.Table} DROP {f.Column};",
                        _ => ""
                    };
                    if (cmd.Length > 0) sb.Append(cmd).Append('\n');
                }
            }
        }
        return sb.ToString();
    }
}

/// <summary>Le o DDL do req direto do dicionario do Diario (somente SELECT, sessao READ ONLY).</summary>
public sealed class DiarioDdlSource(DiarioOptions options) : IDdlSource
{
    public async Task<DdlScriptResult> GetAsync(int req, CancellationToken ct)
    {
        try
        {
            var cs = new MySqlConnectionStringBuilder
            {
                Server = options.Host, Port = (uint)options.Port, UserID = options.User, Password = options.Password,
                Database = options.Database, ConnectionTimeout = 10, DefaultCommandTimeout = 120, Pooling = false,
                SslMode = MySqlSslMode.Preferred,
            }.ConnectionString;
            await using var conn = new MySqlConnection(cs);
            await conn.OpenAsync(ct);
            await using (var ro = new MySqlCommand("SET SESSION TRANSACTION READ ONLY", conn))
                await ro.ExecuteNonQueryAsync(ct);

            await using var cmd = new MySqlCommand(
                "SELECT g.SCR_CODVPL, g.SCR_NOMTAB, g.SCR_TIPOPE, c.CAM_NOMCAM, c.CAM_NOMATU, c.CAM_TIPCAM, c.CAM_TAMANH, c.CAM_NOTNUL, " +
                "c.CAM_DEFAUL, c.CAM_AUTINC, c.CAM_PRIKEY, c.CAM_TIPOPE, g.SCR_VERSAO " +
                "FROM scrger g JOIN scrcam c ON c.CAM_CODSCR = g.SCR_CODIGO WHERE g.SCR_CODVPL = @r " +
                "ORDER BY g.SCR_VERSAO, g.SCR_NOMTAB, c.CAM_ORDCAM, c.CAM_NOMCAM", conn);
            cmd.Parameters.AddWithValue("@r", req);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            string S(int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
            int N(int i) => r.IsDBNull(i) ? 0 : Convert.ToInt32(r.GetValue(i), CultureInfo.InvariantCulture);
            var rows = new List<DiarioRow>();
            while (await r.ReadAsync(ct))
                rows.Add(new DiarioRow(N(0), S(1), N(2), S(3), S(4).Length > 0 ? S(4) : null, S(5), S(6), N(7) == 1, S(8), N(9) == 1, N(10) == 1, N(11), S(12)));

            await r.CloseAsync();

            // scripts livres (antes/depois do DDL): se faltar permissao em movalt a conferencia segue so com o DDL do dicionario
            var before = new List<string>();
            var after = new List<string>();
            var warnings = new List<string>();
            var freeRead = true;
            var statuses = new List<string>();
            try
            {
                await using var fc = new MySqlCommand("SELECT DISTINCT ALT_SCRIPT, ALT_SCRAPO, ALT_BAIALT FROM movalt WHERE PEN_CODIGO = @r", conn);
                fc.Parameters.AddWithValue("@r", req);
                await using var fr = await fc.ExecuteReaderAsync(ct);
                while (await fr.ReadAsync(ct))
                {
                    var b = DiarioDdlBuilder.FreeScript(fr.IsDBNull(0) ? null : fr.GetString(0));
                    var a = DiarioDdlBuilder.FreeScript(fr.IsDBNull(1) ? null : fr.GetString(1));
                    if (b.Length > 0 && !before.Contains(b)) before.Add(b);
                    if (a.Length > 0 && !after.Contains(a)) after.Add(a);
                    var st = DiarioDdlBuilder.StatusText(fr.IsDBNull(2) ? null : fr.GetString(2));
                    if (st is not null && !statuses.Contains(st)) statuses.Add(st);
                }
            }
            catch (MySqlException ex)
            {
                freeRead = false;
                warnings.Add($"Diario: nao foi possivel ler os scripts livres (movalt: {ex.Message}). Peca SELECT em movalt; ate la so o DDL do dicionario e conferido.");
            }

            var ddlParts = DiarioDdlBuilder.BuildParts(rows);
            var parts = before.Select(t => new DdlPart(null, t)).Concat(ddlParts).Concat(after.Select(t => new DdlPart(null, t))).ToList();
            var text = DiarioDdlBuilder.Combine(before, string.Join("\n;\n", ddlParts.Select(p => p.Text)), after);
            // so e "sem DDL" quando o dicionario E os scripts livres foram lidos e estao vazios
            return text.Length == 0
                ? new DdlScriptResult(null, warnings, NoDdl: freeRead, SourceFailed: !freeRead)
                : new DdlScriptResult(new DdlScript(req, text, freeRead ? "Diario (DDL + scripts livres)" : "Diario (so DDL do dicionario)", parts, statuses.Count > 0 ? string.Join(" / ", statuses) : null), warnings);
        }
        catch (MySqlException ex)
        {
            throw new DdlSourceException($"Diario: nao foi possivel ler o req {req}: {ex.Message}", ex);
        }
    }
}

/// <summary>Usa a primeira fonte que tiver o script (pasta antes do Diario). Falha de uma fonte vira aviso e a proxima e tentada.</summary>
public sealed class CompositeDdlSource(params IDdlSource[] sources) : IDdlSource
{
    public async Task<DdlScriptResult> GetAsync(int req, CancellationToken ct)
    {
        var warnings = new List<string>();
        var noDdl = false;
        var failed = false;
        foreach (var s in sources)
        {
            try
            {
                var res = await s.GetAsync(req, ct);
                warnings.AddRange(res.Warnings);
                if (res.Script is not null) return new DdlScriptResult(res.Script, warnings);
                noDdl |= res.NoDdl;
                failed |= res.SourceFailed;
            }
            catch (DdlSourceException ex) { warnings.Add(ex.Message); failed = true; }
        }
        // se alguma fonte falhou, nao da para afirmar "sem DDL"
        return new DdlScriptResult(null, warnings, noDdl && !failed, failed);
    }
}
