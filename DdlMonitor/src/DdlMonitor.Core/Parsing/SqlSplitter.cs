using System.Text;

namespace DdlMonitor.Parsing;

public static class SqlSplitter
{
    /// <summary>Separa o script em comandos por ';' ignorando strings, identificadores com crase e comentarios (-- # /* */).</summary>
    public static IReadOnlyList<string> Split(string sql)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        int i = 0, n = sql.Length;

        void Flush()
        {
            var s = sb.ToString().Trim();
            if (s.Length > 0) result.Add(s);
            sb.Clear();
        }

        while (i < n)
        {
            char c = sql[i];
            if (c is '\'' or '"' or '`')
            {
                i = CopyQuoted(sql, i, sb);
            }
            else if (c == '-' && i + 1 < n && sql[i + 1] == '-')
            {
                i = SkipLine(sql, i);
                sb.Append(' ');
            }
            else if (c == '#')
            {
                i = SkipLine(sql, i);
                sb.Append(' ');
            }
            else if (c == '/' && i + 1 < n && sql[i + 1] == '*')
            {
                int end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? n : end + 2;
                sb.Append(' ');
            }
            else if (c == ';')
            {
                Flush();
                i++;
            }
            else
            {
                sb.Append(c);
                i++;
            }
        }
        Flush();
        return result;
    }

    /// <summary>Divide por um separador fora de aspas e fora de parenteses.</summary>
    public static List<string> SplitTopLevel(string s, char separator)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        int depth = 0, i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (c is '\'' or '"' or '`')
            {
                i = CopyQuoted(s, i, sb);
                continue;
            }
            if (c == '(') depth++;
            else if (c == ')') depth--;
            if (c == separator && depth == 0)
            {
                parts.Add(sb.ToString().Trim());
                sb.Clear();
            }
            else sb.Append(c);
            i++;
        }
        var last = sb.ToString().Trim();
        if (last.Length > 0 || parts.Count > 0) parts.Add(last);
        return parts.Where(p => p.Length > 0).ToList();
    }

    /// <summary>Conteudo do primeiro par de parenteses a partir de <paramref name="open"/> (que aponta o '(').</summary>
    public static string? BalancedContent(string s, int open)
    {
        if (open < 0 || open >= s.Length || s[open] != '(') return null;
        int depth = 0;
        for (int i = open; i < s.Length; i++)
        {
            char c = s[i];
            if (c is '\'' or '"' or '`')
            {
                i = SkipQuoted(s, i) - 1;
                continue;
            }
            if (c == '(') depth++;
            else if (c == ')' && --depth == 0) return s.Substring(open + 1, i - open - 1);
        }
        return null;
    }

    private static int SkipLine(string s, int i)
    {
        while (i < s.Length && s[i] != '\n') i++;
        return i;
    }

    private static int SkipQuoted(string s, int i)
    {
        char q = s[i++];
        while (i < s.Length)
        {
            if (s[i] == '\\' && q != '`') { i += 2; continue; }
            if (s[i] == q)
            {
                if (i + 1 < s.Length && s[i + 1] == q) { i += 2; continue; }
                return i + 1;
            }
            i++;
        }
        return s.Length;
    }

    private static int CopyQuoted(string s, int i, StringBuilder sb)
    {
        int end = SkipQuoted(s, i);
        sb.Append(s, i, end - i);
        return end;
    }
}
