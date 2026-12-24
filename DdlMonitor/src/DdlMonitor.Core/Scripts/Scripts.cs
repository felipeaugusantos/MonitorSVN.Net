using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using DdlMonitor.Configuration;
using DdlMonitor.Parsing;
using MySqlConnector;

namespace DdlMonitor.Scripts;

/// <summary>Texto DDL de um req. <paramref name="Origin"/> diz de onde veio (arquivos ou Diario).</summary>
public sealed record DdlScript(int Req, string Text, string Origin);

/// <summary>Script (ou null se nao ha) e avisos de validacao que vao para o relatorio.</summary>
/// <param name="NoDdl">Uma fonte confiavel (o Diario) respondeu que o req nao tem DDL: nao e falta de cadastro.</param>
public sealed record DdlScriptResult(DdlScript? Script, IReadOnlyList<string> Warnings, bool NoDdl = false)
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
    bool NotNull, string Default, bool AutoInc, bool PrimaryKey, int Op);

/// <summary>Monta o DDL de um req a partir das linhas do dicionario (mesma regra do gerador do Diario).</summary>
public static class DiarioDdlBuilder
{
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
                "c.CAM_DEFAUL, c.CAM_AUTINC, c.CAM_PRIKEY, c.CAM_TIPOPE " +
                "FROM scrger g JOIN scrcam c ON c.CAM_CODSCR = g.SCR_CODIGO WHERE g.SCR_CODVPL = @r " +
                "ORDER BY g.SCR_VERSAO, g.SCR_NOMTAB, c.CAM_ORDCAM, c.CAM_NOMCAM", conn);
            cmd.Parameters.AddWithValue("@r", req);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            string S(int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "";
            int N(int i) => r.IsDBNull(i) ? 0 : Convert.ToInt32(r.GetValue(i), CultureInfo.InvariantCulture);
            var rows = new List<DiarioRow>();
            while (await r.ReadAsync(ct))
                rows.Add(new DiarioRow(N(0), S(1), N(2), S(3), S(4).Length > 0 ? S(4) : null, S(5), S(6), N(7) == 1, S(8), N(9) == 1, N(10) == 1, N(11)));

            var text = DiarioDdlBuilder.Build(rows);
            return text.Length == 0
                ? new DdlScriptResult(null, [], NoDdl: true)
                : new DdlScriptResult(new DdlScript(req, text, "Diario (scrger/scrcam)"), []);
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
        foreach (var s in sources)
        {
            try
            {
                var res = await s.GetAsync(req, ct);
                warnings.AddRange(res.Warnings);
                if (res.Script is not null) return new DdlScriptResult(res.Script, warnings);
                noDdl |= res.NoDdl;
            }
            catch (DdlSourceException ex) { warnings.Add(ex.Message); }
        }
        return new DdlScriptResult(null, warnings, noDdl);
    }
}
