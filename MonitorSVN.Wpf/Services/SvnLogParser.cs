using System.Globalization;
using System.Xml.Linq;

namespace MonitorSVN.Services;

/// <summary>Uma versao tocada por um commit.</summary>
public sealed record SvnChange(string Revision, string Author, DateTime Timestamp, string Version);

public static class SvnLogParser
{
    private static readonly System.Text.RegularExpressions.Regex SchemeAndHost =
        new(@"^[A-Za-z][A-Za-z0-9+.\-]*://[^/]*", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Garante o formato "/caminho/" e remove a URL base caso o usuario tenha colado o endereco completo.</summary>
    public static string NormalizeDir(string dir, string baseUrl)
    {
        var d = dir.Trim();
        if (!string.IsNullOrEmpty(baseUrl))
            d = d.Replace(baseUrl.Trim(), "", StringComparison.OrdinalIgnoreCase).Trim();
        // URL completa colada com outro endereco do mesmo servidor (IP em vez do nome, porta...): fica so o caminho
        d = SchemeAndHost.Replace(d, "", 1);
        if (!d.StartsWith('/')) d = "/" + d;
        if (!d.EndsWith('/')) d += "/";
        return d;
    }

    /// <summary>"^/Plugin-Reforma" (saida do svn info) -> "/Plugin-Reforma/"; "^/" -> "/". Decodifica %XX.</summary>
    public static string NormalizeRepoPath(string relativeUrl)
    {
        var p = relativeUrl.Trim();
        if (p.StartsWith('^')) p = p[1..];
        try { p = Uri.UnescapeDataString(p); } catch (UriFormatException) { }
        if (!p.StartsWith('/')) p = "/" + p;
        if (!p.EndsWith('/')) p += "/";
        return p;
    }

    /// <summary>
    /// Nome de pasta de versao: numeros separados por ponto, com sufixo opcional
    /// (ex.: 379.48.2.30.74.150, 379.48.2.30.74.150.100.C ou 379.48.2.30.74.111_VALPEMEC). O sufixo ".C" tem de 1 a 3 letras, para "FECHADAS" nao entrar. "src", "trunk" e "379.48.02.REV.FECHADAS" nao sao.
    /// </summary>
    public static bool IsVersionName(string name) => VersionName.IsMatch(name);

    /// <summary>
    /// O diretorio monitorado e, ele mesmo, uma pasta de versao (4 grupos de numeros ou mais, como 379.48.2.30.74.111_VALPEMEC).
    /// Exige mais grupos que IsVersionName para nao confundir pastas de nivel acima (ex.: 27.18.379) com uma versao.
    /// </summary>
    public static bool IsVersionDirName(string name) => VersionDirName.IsMatch(name);

    private static readonly System.Text.RegularExpressions.Regex VersionName =
        new(@"^\d+(\.\d+)+(\.[A-Za-z]{1,3})?([_-][A-Za-z0-9_-]+)?$", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex VersionDirName =
        new(@"^\d+(\.\d+){3,}(\.[A-Za-z]{1,3})?([_-][A-Za-z0-9_-]+)?$", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>Maior revisao do log (de qualquer autor ou dia), ou null se o log esta vazio.</summary>
    public static long? MaxRevision(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        long? max = null;
        foreach (var entry in XDocument.Parse(xml).Descendants("logentry"))
            if (long.TryParse((string?)entry.Attribute("revision"), out var r) && (max is null || r > max)) max = r;
        return max;
    }

    /// <summary>Chave de LastRevisions: o mesmo diretorio em outra URL base e outro historico.</summary>
    public static string RevisionKey(string baseUrl, string dir) => baseUrl.Trim().TrimEnd('/') + dir;

    /// <summary>Commits de um unico dia.</summary>
    public static IReadOnlyList<SvnChange> Parse(string xml, string dir, DateOnly day, IEnumerable<string> ignoredUsers) =>
        Parse(xml, dir, day, day, ignoredUsers);

    /// <summary>
    /// Le a saida de "svn log -v -q --xml" e devolve, para cada commit entre <paramref name="from"/> e
    /// <paramref name="to"/> (inclusive, horario local), as versoes (primeira pasta abaixo do diretorio
    /// monitorado) que ele alterou. Copias (copyfrom) sao ignoradas, como no app Delphi, e arquivos soltos
    /// direto no diretorio monitorado nao sao versoes.
    /// </summary>
    public static IReadOnlyList<SvnChange> Parse(string xml, string dir, DateOnly from, DateOnly to,
        IEnumerable<string> ignoredUsers, ICollection<string>? skipped = null)
    {
        var ignored = new HashSet<string>(ignoredUsers, StringComparer.OrdinalIgnoreCase);
        var dirName = dir.TrimEnd('/').Split('/')[^1];
        var dirIsVersion = IsVersionDirName(dirName);
        var result = new List<SvnChange>();
        if (string.IsNullOrWhiteSpace(xml)) return result;

        var doc = XDocument.Parse(xml);

        // diretorio de projeto unico (ex.: /Plugin-Reforma/ com View, Calculo...): se nenhum commit do log
        // mexe em pasta com nome de versao, o proprio diretorio e a versao
        var dirIsProject = !dirIsVersion && !IsVersionName(dirName) && !doc.Descendants("path").Any(p =>
        {
            var t = p.Value;
            var i = t.IndexOf(dir, StringComparison.OrdinalIgnoreCase);
            return i >= 0 && IsVersionName(t[(i + dir.Length)..].Split('/')[0]);
        });

        foreach (var entry in doc.Descendants("logentry"))
        {
            var revision = (string?)entry.Attribute("revision") ?? "";
            var author = (string?)entry.Element("author") ?? "";

            if (!DateTimeOffset.TryParse((string?)entry.Element("date"), CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var utc))
                continue;

            var timestamp = utc.LocalDateTime;
            var day = DateOnly.FromDateTime(timestamp);
            if (day < from || day > to) continue;
            if (ignored.Contains(author)) continue;

            var versions = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var path in entry.Descendants("path"))
            {
                if (path.Attribute("copyfrom-path") != null) continue;

                var text = path.Value;
                var idx = text.IndexOf(dir, StringComparison.OrdinalIgnoreCase);
                if (idx < 0) { skipped?.Add("fora do diretorio: " + text); continue; }

                var rest = text[(idx + dir.Length)..];
                var segment = rest.Split('/')[0];
                if (segment.Length == 0) continue;

                // pasta de versao apagada: nao ha o que gerar (apagar so arquivos dentro dela continua contando)
                if (string.Equals((string?)path.Attribute("action"), "D", StringComparison.OrdinalIgnoreCase) &&
                    rest.TrimEnd('/') == segment) continue;

                // o proprio diretorio monitorado pode ser uma pasta de versao (ex.: .../379.48.2.30.74.111_VALPEMEC/):
                // o que esta dentro dela (src, padrao_atualizado, arquivos soltos) e da versao, nao e outra versao
                if (dirIsVersion && !IsVersionName(segment)) { versions.Add(dirName); continue; }

                // arquivo solto no diretorio monitorado (ex.: leiame.txt): nao e uma pasta de versao
                var isLooseFile = !rest.Contains('/') &&
                                  string.Equals((string?)path.Attribute("kind"), "file", StringComparison.OrdinalIgnoreCase);
                if (isLooseFile) continue;

                if (dirIsProject && !IsVersionName(segment)) { versions.Add(dirName); continue; }

                // pasta que nao tem nome de versao (src, trunk, backup...) nunca vira versao
                if (IsVersionName(segment)) versions.Add(segment);
                else skipped?.Add("pasta sem nome de versao: " + segment);
            }

            foreach (var v in versions)
                result.Add(new SvnChange(revision, author, timestamp, v));
        }

        return result;
    }
}
