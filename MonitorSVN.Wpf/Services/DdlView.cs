using System.Text.RegularExpressions;

namespace MonitorSVN.Services;

/// <summary>Um .sql gerado pela Conferencia de DDL: nome, caminho, tamanho e quantos comandos tem (aproximado).</summary>
public sealed record ScriptFile(string Name, string Path, long Bytes, int Commands)
{
    public string SizeText => Bytes < 1024 ? $"{Bytes} B" : Bytes < 1048576 ? $"{Bytes / 1024.0:N1} KB" : $"{Bytes / 1048576.0:N1} MB";
}

/// <summary>Regras de apresentacao da Conferencia de DDL (so leitura e texto; nada aqui toca em banco).</summary>
public static class DdlView
{
    /// <summary>
    /// Le o numero do requisito de um texto colado ("Req 12345", "Req.: 12345", "#12345", " 12345 ", "requisito 12345").
    /// Texto com outras palavras ou numeros soltos (ex.: "12 e 34") nao e aceito.
    /// </summary>
    public static bool TryParseReq(string? text, out int req)
    {
        req = 0;
        var t = (text ?? "").Trim();
        t = Regex.Replace(t, @"^(requisito|req)\b\.?\s*[:#-]?\s*", "", RegexOptions.IgnoreCase).TrimStart('#', ' ', ':');
        return Regex.IsMatch(t, @"^\d{1,9}$") && int.TryParse(t, out req) && req > 0;
    }

    /// <summary>Mensagem de erro do campo (nulo quando vazio ou valido).</summary>
    public static string? ReqError(string? text) =>
        string.IsNullOrWhiteSpace(text) || TryParseReq(text, out _) ? null : "Informe só o número do requisito (ex.: 12345).";

    /// <summary>
    /// Comandos de um script: linhas que terminam com ";" fora de comentarios. E aproximado (rotinas com ";" por dentro contam a mais).
    /// </summary>
    public static int CountCommands(string sql) =>
        sql.Split('\n').Select(l => l.Trim()).Count(l => l.Length > 0 && !l.StartsWith("--") && !l.StartsWith("#") && l.EndsWith(';'));

    /// <summary>Os .sql da pasta (e subpastas) gravados a partir de <paramref name="since"/>: o que a geracao acabou de criar.</summary>
    public static List<ScriptFile> Inspect(string folder, DateTime since)
    {
        var result = new List<ScriptFile>();
        if (!Directory.Exists(folder)) return result;
        foreach (var path in Directory.EnumerateFiles(folder, "*.sql", SearchOption.AllDirectories))
        {
            try
            {
                var info = new FileInfo(path);
                if (info.LastWriteTime < since.AddSeconds(-2)) continue;
                result.Add(new ScriptFile(info.Name, path, info.Length, CountCommands(File.ReadAllText(path))));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* arquivo em uso: fica fora do cartao */ }
        }
        return result.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Le o .sql para mostrar na tela: no maximo <paramref name="maxChars"/> caracteres, cortando numa quebra de linha. O arquivo inteiro continua em disco.</summary>
    public static (string Text, bool Truncated) ReadPreview(string path, int maxChars = 60000)
    {
        var text = File.ReadAllText(path);
        if (text.Length <= maxChars) return (text, false);
        var cut = text.LastIndexOf('\n', maxChars);
        return (text[..(cut > 0 ? cut : maxChars)].TrimEnd(), true);
    }

    /// <summary>Texto "N de M" / "M requisito(s)" das contagens das listas.</summary>
    public static string CountText(int shown, int total, bool filtered) => filtered ? $"{shown:N0} de {total:N0}" : $"{total:N0} requisito(s)";
}
