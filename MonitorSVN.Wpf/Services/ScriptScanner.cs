using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace MonitorSVN.Services;

/// <summary>Um script .sql encontrado numa pasta de versao.</summary>
public sealed record ScriptRow(string Version, string Name, long Size, string Path, int? Number, bool Duplicate)
{
    /// <summary>Conferencia com o banco modelo; null = nao comparado.</summary>
    public ScriptCheck? Check { get; set; }
    /// <summary>Banco com o qual este script foi conferido (cada versao pode ter o seu); null = nao comparado.</summary>
    public string? Database { get; set; }
    /// <summary>Tem comando destrutivo (DROP TABLE/COLUMN, DELETE, TRUNCATE, UPDATE sem WHERE) que ainda rodaria.</summary>
    public bool HasDanger => !Duplicate && RunMark is null && (Check?.DangerCount ?? 0) > 0;
    /// <summary>Tipos de divergencia dos comandos deste script (para o filtro da tela).</summary>
    public IEnumerable<string> DivergenceKinds => Check is null ? Array.Empty<string>()
        : Check.Commands.Where(c => c.State == CmdState.Diverges && c.RepeatedOf is null && c.DivergenceKind.Length > 0).Select(c => c.DivergenceKind).Distinct();
    /// <summary>Marca do usuario: este script ja foi rodado neste banco (registro do app). Null = sem marca.</summary>
    public RunEntry? RunMark { get; set; }
    public string Status => Duplicate ? "Duplicado" : RunMark is not null ? "Já rodado" : Check?.StatusText ?? "Rodar";
    /// <summary>Entra no .sql unico.</summary>
    /// <summary>Tem comando que diverge do banco e uma sugestao de conserto.</summary>
    public bool HasSuggestions => !Duplicate && RunMark is null && (Check?.HasSuggestions ?? false);
    public bool NeedsRun(bool includeUnverifiable = true) => !Duplicate && RunMark is null && (Check?.NeedsRun(includeUnverifiable) ?? true);
    public string Summary => Duplicate ? "" : RunMark is not null ? $"marcado como rodado em {RunMark.At:dd/MM/yyyy HH:mm}" : Check?.Summary ?? "";
    public string SizeText => Size.ToString("N0");
    /// <summary>Banco da versao, para agrupar.</summary>
    public string DatabaseText => string.IsNullOrEmpty(Database) ? "(sem banco)" : Database;
    /// <summary>Tabela mais usada pelos comandos pendentes, para agrupar.</summary>
    public string MainTable => ScriptsPlan.MainTable(this);
    public string MainTableText => MainTable.Length == 0 ? "(sem tabela)" : MainTable;
    /// <summary>Marca da coluna Ordem: o script usa tabela que outro script pendente cria.</summary>
    public string OrderMark { get; set; } = "";
    /// <summary>Comandos que ainda faltam rodar neste script (coluna da tabela).</summary>
    public int PendingCommands => ScriptsView.PendingCommands(this);
    /// <summary>Aviso visual (junto de texto) de que ainda ha comando destrutivo.</summary>
    public string DangerMark => HasDanger ? "⚠" : "";

    /// <summary>Le o script como texto na codificacao certa (UTF-8 ou ANSI), para conferir com o banco e regravar igual.</summary>
    public string ReadText()
    {
        var bytes = File.ReadAllBytes(Path);
        TextEncoding = ScriptScanner.DetectEncoding(bytes);
        var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return TextEncoding.GetString(bytes, start, bytes.Length - start);
    }

    /// <summary>Codificacao em que o script foi lido por <see cref="ReadText"/> (UTF-8 ou ANSI); o .sql unico grava os comandos igual.</summary>
    public System.Text.Encoding TextEncoding { get; private set; } = System.Text.Encoding.Latin1;
}

/// <summary>Tabela que nao existe no banco e que comandos pendentes usam.</summary>
public sealed class MissingTable
{
    public MissingTable(string database, string table, int commands, List<string> scripts, string? createdBy)
    { Database = database; Table = table; Commands = commands; Scripts = scripts; CreatedBy = createdBy; }
    public string Database { get; }
    public string Table { get; }
    public int Commands { get; set; }
    public List<string> Scripts { get; }
    public string? CreatedBy { get; set; }
    /// <summary>Nome de tabela de historico de exclusao (DEL_xxx ou xxx_DEL): em geral criada pelo proprio sistema, nao por script.</summary>
    public static bool IsHistoryName(string table) =>
        table.StartsWith("DEL_", StringComparison.OrdinalIgnoreCase) || table.EndsWith("_DEL", StringComparison.OrdinalIgnoreCase);
    public bool IsHistory => IsHistoryName(Table);
}

/// <summary>CREATE TABLE de uma tabela ausente, achado num script de alguma versao.</summary>
public sealed record TableCreate(string Table, string Version, string Script, int? Number, string Path, string Text);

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

    /// <summary>
    /// Sugere o banco de uma versao pelo nome: raiz ...\379.48.2.30 e versao 48.2.30.72 -> BANCO_AUTCOM_379_48_02_30_72.
    /// So devolve se esse banco existe em <paramref name="available"/>; senao null.
    /// </summary>
    public static string? SuggestDatabase(string root, string version, IEnumerable<string> available)
    {
        var name = System.IO.Path.GetFileName(root.Trim().TrimEnd('\\', '/'));
        var product = name.Split('.')[0];
        if (product.Length == 0 || !product.All(char.IsDigit)) return null;
        var segs = version.Trim().Split('.');
        if (segs.Length < 2 || segs.Any(s => s.Length == 0 || !s.All(char.IsDigit))) return null;
        var guess = $"BANCO_AUTCOM_{product}_" + string.Join("_", segs.Select(s => s.PadLeft(2, '0')));
        return available.FirstOrDefault(a => a.Equals(guess, StringComparison.OrdinalIgnoreCase));
    }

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
                // DirectoryInfo ja traz o tamanho na propria listagem: sem uma ida a rede por arquivo (milhares de scripts)
                foreach (var fi in new DirectoryInfo(scripts).EnumerateFiles("*.sql", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    if (string.Equals(fi.Name, IgnoredScript, StringComparison.OrdinalIgnoreCase)) continue;
                    found.Add((folder, fi.FullName, fi.Length));
                }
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

    /// <summary>
    /// Procura, em TODAS as pastas de versao da raiz (nao so nas marcadas), o CREATE TABLE de cada tabela de
    /// <paramref name="tables"/>. So le o texto dos scripts que citam alguma delas e a palavra CREATE.
    /// </summary>
    public static List<TableCreate> FindCreates(string root, string subfolder, IEnumerable<string> tables, List<string> problems,
        IProgress<int>? progress = null, CancellationToken ct = default)
    {
        var wanted = new HashSet<string>(tables, StringComparer.OrdinalIgnoreCase);
        var files = new List<(string Version, string Path)>();
        if (wanted.Count == 0) return new();
        foreach (var folder in ListFolders(root))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var versionPath = System.IO.Path.Combine(root, folder);
                var scripts = string.IsNullOrWhiteSpace(subfolder) ? versionPath
                    : Directory.EnumerateDirectories(versionPath)
                        .FirstOrDefault(d => string.Equals(System.IO.Path.GetFileName(d), subfolder, StringComparison.OrdinalIgnoreCase));
                if (scripts is null) continue;
                foreach (var fi in new DirectoryInfo(scripts).EnumerateFiles("*.sql", SearchOption.AllDirectories))
                    if (!string.Equals(fi.Name, IgnoredScript, StringComparison.OrdinalIgnoreCase)) files.Add((folder, fi.FullName));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { lock (problems) problems.Add($"{folder}: {ex.Message}"); }
        }

        var found = new System.Collections.Concurrent.ConcurrentBag<TableCreate>();
        var done = 0;
        Parallel.ForEach(files, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, f =>
        {
            try
            {
                var bytes = File.ReadAllBytes(f.Path);
                var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
                var text = DetectEncoding(bytes).GetString(bytes, start, bytes.Length - start);
                if (text.Contains("CREATE", StringComparison.OrdinalIgnoreCase) && wanted.Any(t => text.Contains(t, StringComparison.OrdinalIgnoreCase)))
                {
                    var name = System.IO.Path.GetFileName(f.Path);
                    foreach (var c in SqlScriptParser.Parse(text))
                        if (c.Kind == SqlKind.CreateTable && c.Table is { } t && wanted.Contains(t))
                            found.Add(new TableCreate(t, f.Version, name, NumberOf(name), f.Path, c.Text.Trim()));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { lock (problems) problems.Add($"{f.Path}: {ex.Message}"); }
            var n = Interlocked.Increment(ref done);
            if (n % 50 == 0) progress?.Report(n);
        });
        // o mais recente primeiro (maior numero; empate: versao maior)
        return found.OrderBy(c => c.Table, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(c => c.Number ?? -1).ThenByDescending(c => c.Version, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Texto do alerta: para cada tabela ausente, o CREATE TABLE mais recente achado e de onde veio.</summary>
    public static string DescribeCreates(IReadOnlyList<MissingTable> missing, IReadOnlyList<TableCreate> creates)
    {
        var sb = new StringBuilder();
        var tables = missing.Select(m => m.Table).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList();
        var withCreate = tables.Count(t => creates.Any(c => string.Equals(c.Table, t, StringComparison.OrdinalIgnoreCase)));
        sb.Append($"-- {tables.Count} tabela(s) usada(s) pelos scripts não existe(m) no banco; CREATE TABLE achado para {withCreate}.\r\n");
        sb.Append("-- Busca feita em todas as versões da pasta. Confira antes de rodar: o app nunca executa nada no banco.\r\n\r\n");
        void Block(string t)
        {
            var mine = creates.Where(c => string.Equals(c.Table, t, StringComparison.OrdinalIgnoreCase)).ToList();
            var use = missing.Where(m => string.Equals(m.Table, t, StringComparison.OrdinalIgnoreCase)).ToList();
            sb.Append($"-- ===== {t} ({use.Sum(m => m.Commands)} comando(s) pendente(s) em {use.SelectMany(m => m.Scripts).Distinct().Count()} script(s)) =====\r\n");
            if (mine.Count == 0) { sb.Append("-- Nenhum script de nenhuma versão tem CREATE TABLE desta tabela.\r\n\r\n"); return; }
            var best = mine[0];
            sb.Append($"-- CREATE mais recente: {best.Script} (versão {best.Version})\r\n");
            if (mine.Count > 1)
                sb.Append("-- Também em: " + string.Join(", ", mine.Skip(1).Select(c => $"{c.Script} ({c.Version})")) + "\r\n");
            sb.Append(best.Text.TrimEnd().TrimEnd(';')).Append(";\r\n\r\n");
        }
        foreach (var t in tables.Where(t => !MissingTable.IsHistoryName(t))) Block(t);
        var history = tables.Where(MissingTable.IsHistoryName).ToList();
        if (history.Count > 0)
        {
            sb.Append($"-- ################ PROVÁVEIS TABELAS DE HISTÓRICO ({history.Count}): DEL_* e *_DEL ################\r\n");
            sb.Append("-- O sistema costuma criar estas tabelas sozinho (histórico de exclusão). Confira antes de rodar o CREATE.\r\n\r\n");
            foreach (var t in history) Block(t);
        }
        return sb.ToString();
    }

    public static string ToCsv(IEnumerable<ScriptRow> rows)
    {
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder("Situação;Versão;Script;Tamanho (bytes);Comandos;Caminho;Banco").Append("\r\n");
        foreach (var r in rows) sb.Append($"{r.Status};{Q(r.Version)};{Q(r.Name)};{r.Size};{Q(r.Summary)};{Q(r.Path)};{Q(r.Database ?? "")}\r\n");
        return sb.ToString();
    }

    /// <summary>Uma linha por comando: serve para investigar divergencias (tipo pedido x tipo no banco) em planilha.</summary>
    public static string ToCommandsCsv(IEnumerable<ScriptRow> rows)
    {
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ") + "\"";
        var sb = new StringBuilder("Situação do script;Versão;Script;Situação do comando;Comando;Objeto;Tipo pedido;Tipo no banco;Detalhe;Repetido em;Divergência;Banco;Atenção").Append("\r\n");
        foreach (var r in rows.Where(r => !r.Duplicate && r.Check is not null))
            foreach (var c in r.Check!.Commands)
                sb.Append($"{r.Status};{Q(r.Version)};{Q(r.Name)};{c.StateText};{Q(c.Cmd.Preview)};{Q(c.Object)};{Q(c.Expected)};{Q(c.Actual)};{Q(c.Detail)};{Q(c.RepeatedOf ?? "")};{Q(c.DivergenceKind)};{Q(r.Database ?? "")};{Q(c.Danger ?? "")}\r\n");
        return sb.ToString();
    }

    /// <summary>Texto em ASCII, para comentarios que vao para arquivos de qualquer codificacao (tira acentos).</summary>
    public static string Ascii(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            sb.Append(c < 128 ? c : '?');
        }
        return sb.ToString();
    }

    /// <summary>UTF-8 (com BOM, ou bytes que so fazem sentido em UTF-8) ou Latin1/ANSI. Quem so tem ASCII tanto faz.</summary>
    public static Encoding DetectEncoding(byte[] data)
    {
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF) return new UTF8Encoding(false);
        if (data.All(b => b < 0x80)) return Encoding.Latin1;
        try
        {
            new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(data);
            return new UTF8Encoding(false);
        }
        catch (DecoderFallbackException) { return Encoding.Latin1; }
    }

    /// <summary>
    /// Junta os scripts a rodar num so arquivo, na ordem, com um cabecalho por script. Script conferido com o banco leva
    /// so os comandos que faltam; os que divergem e os repetidos de outro script ficam como comentario. Os comandos que
    /// nao da para conferir vao numa secao propria, no fim (ou ficam de fora, se <paramref name="includeUnverifiable"/>
    /// for falso). Com <paramref name="includeSuggestions"/>, o que diverge ganha uma secao de sugestoes de conserto
    /// (ALTER ... MODIFY/ADD, DROP + CREATE) para revisar. Os bytes de cada script sao mantidos como estao (so tira o BOM),
    /// na codificacao em que o script foi lido (UTF-8 ou ANSI).
    /// </summary>
    public static byte[] Combine(IEnumerable<ScriptRow> rows, List<string> problems, bool includeUnverifiable = true,
        string? database = null, bool includeSuggestions = false)
    {
        using var ms = new MemoryStream();
        void Put(string s) => ms.Write(Encoding.Latin1.GetBytes(s));
        void Command(SqlCommand c, Encoding enc, string? danger = null)
        {
            if (danger is not null) Put("-- ATENCAO: " + Ascii(danger) + "\r\n");
            var text = c.Text.Trim();
            var bytes = enc.GetBytes(text);
            if (c.Delimiter is null)
            {
                ms.Write(bytes);
                Put(text.EndsWith(';') ? "\r\n" : "\r\n;\r\n");
            }
            else
            {
                Put($"DELIMITER {c.Delimiter}\r\n");
                ms.Write(bytes);
                Put($"{c.Delimiter}\r\nDELIMITER ;\r\n");
            }
        }
        static string OneLine(string s) => Ascii(s.Replace('\r', ' ').Replace('\n', ' '));

        var list = rows.Where(r => r.NeedsRun(includeUnverifiable)).ToList();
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
                Put($"-- ===== {Ascii(r.Name)} (versao {Ascii(r.Version)}) =====\r\n");
                ms.Write(data, start, data.Length - start);
                Put("\r\n\r\n");
                continue;
            }
            var pending = r.Check.Commands.Where(c => c.PendingMissing).ToList();
            if (pending.Count > 0 || r.Check.Commands.Any(c => c.State == CmdState.Diverges || c.RepeatedOf is not null))
            {
                Put($"-- ===== {Ascii(r.Name)} (versao {Ascii(r.Version)}): {pending.Count} de {r.Check.Commands.Count} comando(s) =====\r\n");
                foreach (var c in r.Check.Commands.Where(c => c.State == CmdState.Diverges))
                    Put("-- DIVERGE (nao incluido): " + OneLine(c.Detail) + "\r\n");
                foreach (var c in r.Check.Commands.Where(c => c.RepeatedOf is not null))
                    Put($"-- REPETIDO (ja incluido por {Ascii(c.RepeatedOf!)}): {OneLine(c.Cmd.Preview)}\r\n");
                foreach (var c in pending) Command(c.Cmd, r.TextEncoding, c.Danger);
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
                Put($"-- ===== {Ascii(row.Name)} (versao {Ascii(row.Version)}): {cmds.Count} comando(s) nao verificavel(is) =====\r\n");
                foreach (var c in cmds) Command(c.Cmd, row.TextEncoding, c.Danger);
                Put("\r\n");
            }
        }
        if (skipped > 0) Put($"-- {skipped} comando(s) nao verificavel(is) nao incluido(s).\r\n");

        if (includeSuggestions)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var any = false;
            foreach (var r in rows.Where(r => !r.Duplicate && r.RunMark is null && r.Check is not null))
            {
                var items = r.Check!.Commands.Where(c => c.Suggestions.Count > 0).ToList();
                var header = false;
                foreach (var c in items)
                {
                    var key = string.Join("\n", c.Suggestions.Select(x => System.Text.RegularExpressions.Regex.Replace(x.Text.ToLowerInvariant(), @"\s+", " ").Trim()));
                    if (!seen.Add(key)) continue;
                    if (!any)
                    {
                        Put("-- ##########################################################################\r\n");
                        Put("-- SUGESTOES PARA O QUE DIVERGE DO BANCO. REVISE ANTES DE RODAR:\r\n");
                        Put("-- mudar o tipo de uma coluna que ja existe pode perder dados; recriar procedure/trigger\r\n");
                        Put("-- troca a versao que esta no banco.\r\n");
                        Put("-- ##########################################################################\r\n\r\n");
                        any = true;
                    }
                    if (!header) { Put($"-- ===== {Ascii(r.Name)} (versao {Ascii(r.Version)}) =====\r\n"); header = true; }
                    Put("-- " + OneLine(c.Detail) + "\r\n");
                    foreach (var sg in c.Suggestions) Command(sg, r.TextEncoding);
                    Put("\r\n");
                }
            }
        }

        // comandos em tabela que nao existe no banco modelo: rodariam com erro; ficam so como comentario
        var absentRows = rows.Where(r => !r.Duplicate && r.RunMark is null && r.Check is not null && r.Check.Commands.Any(c => c.PendingTableAbsent)).ToList();
        if (absentRows.Count > 0)
        {
            Put("-- ##########################################################################\r\n");
            Put("-- COMANDOS EM TABELA QUE NAO EXISTE NO BANCO MODELO (nao incluidos).\r\n");
            Put("-- Rodariam com erro: a tabela precisa ser criada antes (CREATE TABLE) ou o banco esta desatualizado.\r\n");
            Put("-- ##########################################################################\r\n\r\n");
            foreach (var r in absentRows)
            {
                var cmds = r.Check!.Commands.Where(c => c.PendingTableAbsent).ToList();
                Put($"-- ===== {Ascii(r.Name)} (versao {Ascii(r.Version)}): {cmds.Count} comando(s) =====\r\n");
                foreach (var c in cmds) Put("-- " + OneLine(c.Cmd.Preview) + "\r\n");
                Put("\r\n");
            }
        }

        var body = ms.ToArray();
        // evita rodar no banco errado: o arquivo ja abre no banco escolhido
        if (string.IsNullOrWhiteSpace(database) || body.Length == 0) return body;
        var head = Encoding.UTF8.GetBytes($"-- Banco modelo: {database}\r\nUSE `{database.Replace("`", "``")}`;\r\n\r\n");
        return head.Concat(body).ToArray();
    }
}
