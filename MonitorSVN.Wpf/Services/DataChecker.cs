using System.Text.RegularExpressions;

namespace MonitorSVN.Services;

/// <summary>
/// Consulta de leitura ao banco: recebe um SELECT e devolve os numeros da primeira linha do resultado,
/// ou o erro (null nos valores) quando nao deu para consultar.
/// </summary>
public delegate (long[]? Values, string? Error) DataQuery(string select);

/// <summary>
/// Confere INSERT, UPDATE e DELETE simples com o que ja esta nos dados, so com SELECT:
/// INSERT pela chave primaria, UPDATE e DELETE contando as linhas que ainda nao estao no estado pedido.
/// O que nao da para entender com seguranca (expressoes, ON DUPLICATE KEY, INSERT ... SELECT) continua nao verificavel.
/// </summary>
public static class DataChecker
{
    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled;
    private const int MaxRows = 500;
    private const int Chunk = 100;

    private static readonly Regex InsertRx = new(
        @"^\s*INSERT\s+(?:LOW_PRIORITY\s+|DELAYED\s+|HIGH_PRIORITY\s+)?(?:IGNORE\s+)?(?:INTO\s+)?(?:`?\w+`?\.)?`?(?<t>\w+)`?\s*(?:\((?<cols>[^)]*)\)\s*)?VALUES?\s*(?<vals>.*?)\s*;?\s*$", Opt);
    private static readonly Regex UpdateRx = new(
        @"^\s*UPDATE\s+(?:LOW_PRIORITY\s+)?(?:IGNORE\s+)?(?:`?\w+`?\.)?`?(?<t>\w+)`?\s+SET\s+(?<set>.+?)(?:\s+WHERE\s+(?<w>.+?))?\s*;?\s*$", Opt);
    private static readonly Regex DeleteRx = new(
        @"^\s*DELETE\s+(?:LOW_PRIORITY\s+|QUICK\s+|IGNORE\s+)*FROM\s+(?:`?\w+`?\.)?`?(?<t>\w+)`?(?:\s+WHERE\s+(?<w>.+?))?\s*;?\s*$", Opt);
    private static readonly Regex Num = new(@"^[+-]?\d+(?:\.\d+)?$", RegexOptions.Compiled);
    private static readonly Regex Str = new(@"^'(?:[^'\\]|\\.|'')*'$", Opt);
    private static readonly Regex StrAny = new(@"'(?:[^'\\]|\\.|'')*'", Opt);
    private static readonly Regex OrderLimit = new(@"\b(?:ORDER\s+BY|LIMIT)\b", Opt);
    private static readonly Regex SetPair = new(@"^`?(?<c>\w+)`?\s*=\s*(?<v>.+)$", Opt);

    private static bool IsLiteral(string v) => Num.IsMatch(v) || Str.IsMatch(v) || v.Equals("NULL", StringComparison.OrdinalIgnoreCase);
    private static bool IsKeyLiteral(string v) => Num.IsMatch(v) || Str.IsMatch(v);
    private static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Null = nao e um INSERT/UPDATE/DELETE que este conferidor entenda (o comando segue como estava).</summary>
    public static CheckedCommand? Check(SqlCommand cmd, DbSchema schema, DataQuery probe)
    {
        var text = SqlScriptParser.StripComments(cmd.Text).Trim();
        Match m;
        if ((m = InsertRx.Match(text)).Success) return Insert(cmd, schema, probe, m);
        if ((m = UpdateRx.Match(text)).Success) return Update(cmd, schema, probe, m);
        if ((m = DeleteRx.Match(text)).Success) return Delete(cmd, schema, probe, m);
        return null;
    }

    private static CheckedCommand Result(SqlCommand cmd, CmdState s, string detail, string table = "", string expected = "", string actual = "") =>
        new(cmd, s, detail) { Object = table, Expected = expected, Actual = actual };

    private static CheckedCommand Skip(SqlCommand cmd, string why, string table = "") =>
        Result(cmd, CmdState.Unverifiable, why, table);

    private static CheckedCommand UnsafeWhere(SqlCommand cmd, string table) =>
        Skip(cmd, "O WHERE não é uma condição simples (tem \";\", INTO, parênteses ou aspas sem par): não é conferido.", table);

    /// <summary>Divide em virgulas fora de aspas e parenteses.</summary>
    private static List<string> SplitTop(string s)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '\'')
            {
                for (i++; i < s.Length; i++)
                {
                    if (s[i] == '\\') i++;
                    else if (s[i] == '\'') { if (i + 1 < s.Length && s[i + 1] == '\'') i++; else break; }
                }
            }
            else if (c == '(') depth++;
            else if (c == ')') depth--;
            else if (c == ',' && depth == 0) { parts.Add(s[start..i].Trim()); start = i + 1; }
        }
        parts.Add(s[start..].Trim());
        return parts;
    }

    /// <summary>Le "(a, b), (c, d)" em linhas de valores; null se nao estiver nesse formato. <paramref name="rest"/> e o que sobra depois.</summary>
    private static List<List<string>>? ParseTuples(string s, out string rest)
    {
        rest = "";
        var rows = new List<List<string>>();
        var i = 0;
        while (true)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            if (i >= s.Length || s[i] != '(') { rest = s[Math.Min(i, s.Length)..].Trim(); return rows.Count > 0 ? rows : null; }
            var depth = 0;
            var j = i;
            for (; j < s.Length; j++)
            {
                if (s[j] == '\'')
                {
                    for (j++; j < s.Length; j++)
                    {
                        if (s[j] == '\\') j++;
                        else if (s[j] == '\'') { if (j + 1 < s.Length && s[j + 1] == '\'') j++; else break; }
                    }
                }
                else if (s[j] == '(') depth++;
                else if (s[j] == ')' && --depth == 0) break;
            }
            if (j >= s.Length) return null;
            rows.Add(SplitTop(s[(i + 1)..j]));
            i = j + 1;
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            if (i < s.Length && s[i] == ',') { i++; continue; }
            rest = s[Math.Min(i, s.Length)..].Trim();
            return rows;
        }
    }

    private static CheckedCommand Insert(SqlCommand cmd, DbSchema schema, DataQuery probe, Match m)
    {
        var t = m.Groups["t"].Value;
        if (!schema.Canonical.TryGetValue(t, out var real)) return Skip(cmd, $"A tabela {t} não existe no banco.", t);
        var cols = m.Groups["cols"].Success
            ? m.Groups["cols"].Value.Split(',').Select(c => c.Trim().Trim('`')).Where(c => c.Length > 0).ToList()
            : schema.Tables[real].Keys.ToList();
        var rows = ParseTuples(m.Groups["vals"].Value, out var rest);
        if (rows is null) return Skip(cmd, "Não deu para ler os valores do INSERT.", real);
        if (rest.Length > 0) return Skip(cmd, "INSERT com ON DUPLICATE KEY ou texto depois dos valores: não dá para conferir.", real);
        if (rows.Any(r => r.Count != cols.Count)) return Skip(cmd, "O número de valores é diferente do número de colunas.", real);
        if (rows.Count > MaxRows) return Skip(cmd, $"INSERT com mais de {MaxRows} linhas: não é conferido.", real);
        if (!schema.PrimaryKeys.TryGetValue(real, out var pk) || pk.Count == 0)
            return Skip(cmd, $"A tabela {real} não tem chave primária: não dá para saber se a linha já existe.", real);
        var idx = pk.Select(k => cols.FindIndex(c => Eq(c, k))).ToList();
        if (idx.Any(i => i < 0)) return Skip(cmd, "O INSERT não informa toda a chave primária (provavelmente é automática).", real);
        if (rows.Any(r => idx.Any(i => !IsKeyLiteral(r[i])))) return Skip(cmd, "O valor da chave primária não é um número ou texto simples.", real);

        var existing = 0;
        for (var from = 0; from < rows.Count; from += Chunk)
        {
            var part = rows.Skip(from).Take(Chunk).ToList();
            var sql = "SELECT " + string.Join(", ", part.Select(r =>
                $"EXISTS(SELECT 1 FROM `{real}` WHERE " + string.Join(" AND ", pk.Select((k, j) => $"`{k}` = {r[idx[j]]}")) + ")"));
            var (values, error) = probe(sql);
            if (values is null || values.Length != part.Count) return Skip(cmd, "Não foi possível consultar o banco: " + (error ?? "resposta inesperada") + ".", real);
            existing += values.Count(v => v != 0);
        }
        var keyText = string.Join(", ", pk);
        var expected = $"{rows.Count} linha(s)";
        var actual = $"{existing} já existem";
        if (existing == rows.Count) return Result(cmd, CmdState.Exists, $"As {rows.Count} linha(s) já existem em {real} (chave {keyText}).", real, expected, actual);
        if (existing == 0) return Result(cmd, CmdState.Missing, $"Nenhuma das {rows.Count} linha(s) existe em {real} (chave {keyText}).", real, expected, actual);
        return Result(cmd, CmdState.Diverges,
            $"{existing} de {rows.Count} linha(s) já existem em {real} (chave {keyText}). Rodar o INSERT inteiro daria erro de chave duplicada: revise.", real, expected, actual);
    }

    private static string? WhereOf(Match m) => m.Groups["w"].Success ? m.Groups["w"].Value.Trim() : null;
    private static bool HasOrderLimit(string? w) => w is not null && OrderLimit.IsMatch(StrAny.Replace(w, "''"));

    private static CheckedCommand? Update(SqlCommand cmd, DbSchema schema, DataQuery probe, Match m)
    {
        var t = m.Groups["t"].Value;
        var w = WhereOf(m);
        if (HasOrderLimit(w)) return null;
        if (!schema.Canonical.TryGetValue(t, out var real)) return Skip(cmd, $"A tabela {t} não existe no banco.", t);
        if (w is not null && !SqlGuard.IsContained(w)) return UnsafeWhere(cmd, real);
        var sets = new List<(string Col, string Val)>();
        foreach (var part in SplitTop(m.Groups["set"].Value))
        {
            var p = SetPair.Match(part);
            if (!p.Success) return Skip(cmd, "Não deu para ler o SET do UPDATE.", real);
            var v = p.Groups["v"].Value.Trim();
            if (!IsLiteral(v)) return Skip(cmd, "O SET usa uma expressão (não só um valor): não dá para conferir.", real);
            if (!schema.Tables[real].ContainsKey(p.Groups["c"].Value)) return Skip(cmd, $"A coluna {real}.{p.Groups["c"].Value} não existe no banco.", real);
            sets.Add((p.Groups["c"].Value, v));
        }
        var same = string.Join(" AND ", sets.Select(s => $"`{s.Col}` <=> {s.Val}"));
        var sql = $"SELECT COUNT(*) FROM `{real}` WHERE " + (w is null ? "" : $"({w}) AND ") + $"NOT ({same})";
        var (values, error) = probe(sql);
        if (values is null || values.Length != 1) return Skip(cmd, "Não foi possível consultar o banco: " + (error ?? "resposta inesperada") + ".", real);
        return values[0] == 0
            ? Result(cmd, CmdState.Exists, $"Nenhuma linha de {real} precisa mudar: as que casam com o WHERE já têm os valores do SET.", real, "valores do SET", "0 linha(s) diferem")
            : Result(cmd, CmdState.Missing, $"{values[0]} linha(s) de {real} ainda não têm os valores do SET.", real, "valores do SET", $"{values[0]} linha(s) diferem");
    }

    private static CheckedCommand? Delete(SqlCommand cmd, DbSchema schema, DataQuery probe, Match m)
    {
        var t = m.Groups["t"].Value;
        var w = WhereOf(m);
        if (HasOrderLimit(w)) return null;
        if (!schema.Canonical.TryGetValue(t, out var real)) return Skip(cmd, $"A tabela {t} não existe no banco.", t);
        if (w is not null && !SqlGuard.IsContained(w)) return UnsafeWhere(cmd, real);
        var sql = $"SELECT COUNT(*) FROM `{real}`" + (w is null ? "" : $" WHERE ({w})");
        var (values, error) = probe(sql);
        if (values is null || values.Length != 1) return Skip(cmd, "Não foi possível consultar o banco: " + (error ?? "resposta inesperada") + ".", real);
        return values[0] == 0
            ? Result(cmd, CmdState.Exists, $"Não há linhas de {real} para apagar: o DELETE já foi aplicado.", real, "0 linha(s) a apagar", "0 linha(s)")
            : Result(cmd, CmdState.Missing, $"{values[0]} linha(s) de {real} ainda existem e seriam apagadas.", real, "0 linha(s) a apagar", $"{values[0]} linha(s)");
    }
}

/// <summary>
/// O texto dos scripts entra nos SELECT da conferencia, e o servidor aceita varios comandos numa consulta so.
/// Por isso nada que saia da posicao em que foi colocado pode ser enviado.
/// </summary>
public static class SqlGuard
{
    /// <summary>
    /// True quando, fora de textos e nomes entre aspas, o trecho nao tem ";" (outro comando) nem INTO (gravar
    /// arquivo no servidor), e todos os parenteses e aspas fecham sem sair do trecho (ex.: um UNION solto).
    /// Recebe o SQL ja sem comentarios; um que tenha sobrado fora das aspas reprova o trecho.
    /// O sql_mode do servidor nao e alterado (mudaria o sentido das condicoes), entao o trecho precisa passar
    /// nas tres formas de ler aspas: padrao, ANSI_QUOTES (nome entre aspas nao usa "\") e NO_BACKSLASH_ESCAPES.
    /// </summary>
    public static bool IsContained(string sql) =>
        IsContained(sql, singleEscapes: true, doubleEscapes: true)
        && IsContained(sql, singleEscapes: true, doubleEscapes: false)
        && IsContained(sql, singleEscapes: false, doubleEscapes: false);

    private static bool IsContained(string sql, bool singleEscapes, bool doubleEscapes)
    {
        var depth = 0;
        var outside = new System.Text.StringBuilder(sql.Length);
        for (var i = 0; i < sql.Length; i++)
        {
            var c = sql[i];
            if (c is '\'' or '"' or '`')
            {
                var closed = false;
                for (i++; i < sql.Length && !closed; i++)
                {
                    if (sql[i] == '\\' && (c == '\'' && singleEscapes || c == '"' && doubleEscapes)) i++;
                    else if (sql[i] == c)
                    {
                        if (i + 1 < sql.Length && sql[i + 1] == c) i++;   // aspas dobradas
                        else closed = true;
                    }
                }
                if (!closed) return false;
                i--;
                outside.Append(' ');
                continue;
            }
            if (c == ';' || c == '#') return false;
            if (i + 1 < sql.Length && (c == '-' && sql[i + 1] == '-' || c == '/' && sql[i + 1] == '*')) return false;
            if (c == '(') depth++;
            else if (c == ')' && --depth < 0) return false;
            outside.Append(c);
        }
        return depth == 0 && !Regex.IsMatch(outside.ToString(), @"\bINTO\b", RegexOptions.IgnoreCase);
    }

    /// <summary>Um unico SELECT, sem gravar nada.</summary>
    public static bool IsReadOnlyQuery(string sql) =>
        sql.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase) && IsContained(sql);
}

/// <summary>Avisa de comandos que apagam ou alteram dados em massa.</summary>
public static class SqlDanger
{
    private static readonly Regex StrAny = new(@"'(?:[^'\\]|\\.|'')*'", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex Truncate = new(@"^\s*TRUNCATE\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DropDb = new(@"^\s*DROP\s+(?:DATABASE|SCHEMA)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Delete = new(@"^\s*DELETE\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Update = new(@"^\s*UPDATE\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Where = new(@"\bWHERE\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string? Of(SqlCommand c)
    {
        switch (c.Kind)
        {
            case SqlKind.DropTable: return "DROP TABLE apaga a tabela e todos os dados dela.";
            case SqlKind.DropColumn: return "DROP COLUMN apaga a coluna e os dados dela.";
            case SqlKind.Other: break;
            default: return null;
        }
        var s = StrAny.Replace(SqlScriptParser.StripComments(c.Text), "''");
        if (Truncate.IsMatch(s)) return "TRUNCATE apaga todas as linhas da tabela.";
        if (DropDb.IsMatch(s)) return "DROP DATABASE apaga o banco inteiro.";
        if (Delete.IsMatch(s)) return Where.IsMatch(s) ? "DELETE apaga linhas." : "DELETE sem WHERE apaga todas as linhas da tabela.";
        if (Update.IsMatch(s) && !Where.IsMatch(s)) return "UPDATE sem WHERE altera todas as linhas da tabela.";
        return null;
    }
}
