using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace MonitorSVN.Services;

/// <summary>Um script .sql encontrado numa pasta de versao.</summary>
public sealed record ScriptRow(string Version, string Name, long Size, string Path, int? Number, bool Duplicate)
{
    /// <summary>Conferencia com o banco modelo; null = nao comparado.</summary>
    public ScriptCheck? Check { get; set; }
    /// <summary>Marca do usuario: este script ja foi rodado neste banco (registro do app). Null = sem marca.</summary>
    public RunEntry? RunMark { get; set; }
    public string Status => Duplicate ? "Duplicado" : RunMark is not null ? "Já rodado" : Check?.StatusText ?? "Rodar";
    /// <summary>Entra no .sql unico.</summary>
    public bool NeedsRun(bool includeUnverifiable = true) => !Duplicate && RunMark is null && (Check?.NeedsRun(includeUnverifiable) ?? true);
    public string Summary => Duplicate ? "" : RunMark is not null ? $"marcado como rodado em {RunMark.At:dd/MM/yyyy HH:mm}" : Check?.Summary ?? "";
    public string SizeText => Size.ToString("N0");

    /// <summary>Le o script como texto sem perder byte nenhum (Latin1), para conferir e para regravar igual.</summary>
    public string ReadText() => System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(Path));
}

/// <summary>
/// Varre as pastas de versao (uma por versao) atras dos scripts .sql, dentro da subpasta de scripts (SCRIPTS) e das
/// pastas abaixo dela. Um script e duplicado quando outro de mesmo nome e mesmo tamanho ja apareceu antes.
/// </summary>
public static class ScriptScanner
{
    public const string DefaultSubfolder = "SCRIPTS";
    /// <summary>Script antigo, sem numero, que nunca entra na lista.</summary>
    public const string IgnoredScript = "ScriptNT.sql";
    private static readonly Regex NumberRx = new(@"(\d+)\.sql$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Nomes das pastas que ficam logo abaixo da raiz.</summary>
    public static List<string> ListFolders(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return new();
        try
        {
            return Directory.EnumerateDirectories(root).Select(System.IO.Path.GetFileName).OfType<string>()
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(); }
    }

    public static int? NumberOf(string fileName)
    {
        var m = NumberRx.Match(fileName);
        return m.Success && int.TryParse(m.Groups[1].Value, out var n) ? n : null;
    }

    /// <summary>Le os scripts das pastas marcadas. Problemas de leitura vao para <paramref name="problems"/>.</summary>
    public static List<ScriptRow> Scan(string root, IEnumerable<string> folders, string subfolder, List<string> problems, CancellationToken ct = default)
    {
        var found = new List<(string Version, string Path, long Size)>();
        foreach (var folder in folders)
        {
            ct.ThrowIfCancellationRequested();
            var versionPath = System.IO.Path.Combine(root, folder);
            string? scripts = null;
            try
            {
                scripts = string.IsNullOrWhiteSpace(subfolder) ? versionPath
                    : Directory.EnumerateDirectories(versionPath)
                        .FirstOrDefault(d => string.Equals(System.IO.Path.GetFileName(d), subfolder, StringComparison.OrdinalIgnoreCase));
                if (scripts is null) { problems.Add($"{folder}: não tem a pasta {subfolder}."); continue; }
                foreach (var f in Directory.EnumerateFiles(scripts, "*.sql", SearchOption.AllDirectories)
                             .Where(f => !string.Equals(System.IO.Path.GetFileName(f), IgnoredScript, StringComparison.OrdinalIgnoreCase)))
                    found.Add((folder, f, new FileInfo(f).Length));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add($"{folder}: {ex.Message}");
            }
        }

        // ordem de execucao: pelo numero (sem numero primeiro), depois nome e versao
        var ordered = found
            .OrderBy(x => NumberOf(System.IO.Path.GetFileName(x.Path)) ?? -1)
            .ThenBy(x => System.IO.Path.GetFileName(x.Path), StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Version, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rows = new List<ScriptRow>();
        foreach (var x in ordered)
        {
            var name = System.IO.Path.GetFileName(x.Path);
            rows.Add(new ScriptRow(x.Version, name, x.Size, x.Path, NumberOf(name), !seen.Add($"{name}|{x.Size}")));
        }
        return rows;
    }

    public static string ToCsv(IEnumerable<ScriptRow> rows)
    {
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder("Situação;Versão;Script;Tamanho (bytes);Comandos;Caminho").Append("\r\n");
        foreach (var r in rows) sb.Append($"{r.Status};{Q(r.Version)};{Q(r.Name)};{r.Size};{Q(r.Summary)};{Q(r.Path)}\r\n");
        return sb.ToString();
    }

    /// <summary>
    /// Junta os scripts a rodar num so arquivo, na ordem, com um cabecalho por script. Script conferido com o banco leva
    /// so os comandos que faltam; os que divergem e os repetidos de outro script ficam como comentario. Os comandos que
    /// nao da para conferir vao numa secao propria, no fim (ou ficam de fora, se <paramref name="includeUnverifiable"/>
    /// for falso). Os bytes sao mantidos como estao (so tira o BOM), para nao estragar acentos ANSI.
    /// </summary>
    public static byte[] Combine(IEnumerable<ScriptRow> rows, List<string> problems, bool includeUnverifiable = true, string? database = null)
    {
        using var ms = new MemoryStream();
        void Put(string s) => ms.Write(Encoding.Latin1.GetBytes(s));
        void Command(SqlCommand c)
        {
            var text = c.Text.Trim();
            if (c.Delimiter is null)
                Put(text.EndsWith(';') ? text + "\r\n" : text + "\r\n;\r\n");
            else
                Put($"DELIMITER {c.Delimiter}\r\n{text}{c.Delimiter}\r\nDELIMITER ;\r\n");
        }
        static string OneLine(string s) => s.Replace('\r', ' ').Replace('\n', ' ');

        var list = rows.Where(r => r.NeedsRun(includeUnverifiable)).ToList();
        // evita rodar no banco errado: o arquivo ja abre no banco escolhido
        if (!string.IsNullOrWhiteSpace(database) && list.Count > 0)
            Put($"-- Banco modelo: {database}\r\nUSE `{database.Replace("`", "``")}`;\r\n\r\n");
        var unverifiable = new List<(ScriptRow Row, List<CheckedCommand> Cmds)>();
        var skipped = 0;
        foreach (var r in list)
        {
            if (r.Check is null)
            {
                byte[] data;
                try { data = File.ReadAllBytes(r.Path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add($"{r.Name}: {ex.Message}"); continue; }
                var start = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
                Put($"-- ===== {r.Name} (versao {r.Version}) =====\r\n");
                ms.Write(data, start, data.Length - start);
                Put("\r\n\r\n");
                continue;
            }
            var pending = r.Check.Commands.Where(c => c.PendingMissing).ToList();
            if (pending.Count > 0 || r.Check.Commands.Any(c => c.State == CmdState.Diverges || c.RepeatedOf is not null))
            {
                Put($"-- ===== {r.Name} (versao {r.Version}): {pending.Count} de {r.Check.Commands.Count} comando(s) =====\r\n");
                foreach (var c in r.Check.Commands.Where(c => c.State == CmdState.Diverges))
                    Put("-- DIVERGE (nao incluido): " + OneLine(c.Detail) + "\r\n");
                foreach (var c in r.Check.Commands.Where(c => c.RepeatedOf is not null))
                    Put($"-- REPETIDO (ja incluido por {c.RepeatedOf}): {OneLine(c.Cmd.Preview)}\r\n");
                foreach (var c in pending) Command(c.Cmd);
                Put("\r\n");
            }
            var un = r.Check.Commands.Where(c => c.PendingUnverifiable).ToList();
            if (un.Count > 0)
            {
                if (includeUnverifiable) unverifiable.Add((r, un));
                else skipped += un.Count;
            }
        }
        if (unverifiable.Count > 0)
        {
            Put("-- ##########################################################################\r\n");
            Put("-- COMANDOS QUE NAO DA PARA CONFERIR PELA ESTRUTURA DO BANCO (dados etc.).\r\n");
            Put("-- Revise antes de rodar: podem ja ter sido executados.\r\n");
            Put("-- ##########################################################################\r\n\r\n");
            foreach (var (row, cmds) in unverifiable)
            {
                Put($"-- ===== {row.Name} (versao {row.Version}): {cmds.Count} comando(s) nao verificavel(is) =====\r\n");
                foreach (var c in cmds) Command(c.Cmd);
                Put("\r\n");
            }
        }
        if (skipped > 0) Put($"-- {skipped} comando(s) nao verificavel(is) nao incluido(s).\r\n");
        return ms.ToArray();
    }
}
