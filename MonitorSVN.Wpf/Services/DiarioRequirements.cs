using System.Text;
using MySqlConnector;

namespace MonitorSVN.Services;

/// <summary>Campo de um requisito no dicionario de DDL do Diario (tabelas scrger/scrcam).</summary>
public sealed record DiarioField(int Requirement, string Table, string Column, string? OldName, string Type, string Size,
    bool NotNull, string Default, bool AutoInc, bool PrimaryKey, int Op, int ScriptType)
{
    public const int OpNew = 100, OpEdit = 200, OpRename = 300, OpRemove = 400;
    public const int ScriptCreate = 1;
}

public enum DiarioState { Exists, Missing, TableAbsent, NotChecked }

public sealed record DiarioFieldCheck(DiarioField Field, DiarioState State, string Command);

/// <summary>Le do Diario (so SELECT, sessao somente leitura) os campos novos dos requisitos de uma versao do DDL.</summary>
public static class DiarioSource
{
    private static string Conn(string host, int port, string user, string password, string database) =>
        new MySqlConnectionStringBuilder
        {
            Server = host.Trim(), Port = (uint)port, UserID = user.Trim(), Password = password, Database = database.Trim(),
            ConnectionTimeout = 10, DefaultCommandTimeout = 120, Pooling = false, SslMode = MySqlSslMode.Preferred
        }.ConnectionString;

    private static async Task<MySqlConnection> OpenAsync(string host, int port, string user, string password, string database, CancellationToken ct)
    {
        var conn = new MySqlConnection(Conn(host, port, user, password, database));
        await conn.OpenAsync(ct);
        await using var ro = new MySqlCommand("SET SESSION TRANSACTION READ ONLY", conn);
        await ro.ExecuteNonQueryAsync(ct);
        return conn;
    }

    /// <summary>Versoes de DDL que tem requisito com campos (scrger.SCR_VERSAO), da mais recente para a mais antiga.</summary>
    public static async Task<List<string>> ListVersionsAsync(string host, int port, string user, string password, string database, CancellationToken ct)
    {
        try
        {
            await using var conn = await OpenAsync(host, port, user, password, database, ct);
            await using var cmd = new MySqlCommand("SELECT DISTINCT SCR_VERSAO FROM scrger WHERE SCR_VERSAO IS NOT NULL AND SCR_VERSAO <> '' ORDER BY SCR_VERSAO DESC LIMIT 300", conn);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            var list = new List<string>();
            while (await r.ReadAsync(ct)) list.Add(r.GetString(0));
            return list;
        }
        catch (MySqlException ex) { throw new InvalidOperationException("versões do Diário: " + ex.Message, ex); }
    }

    public static async Task<List<DiarioField>> LoadFieldsAsync(string host, int port, string user, string password, string database, string ddlVersion, CancellationToken ct, int? requirement = null)
    {
        try
        {
            await using var conn = await OpenAsync(host, port, user, password, database, ct);
            await using var cmd = new MySqlCommand(
                "SELECT g.SCR_CODVPL, g.SCR_NOMTAB, g.SCR_TIPOPE, c.CAM_NOMCAM, c.CAM_NOMATU, c.CAM_TIPCAM, c.CAM_TAMANH, c.CAM_NOTNUL, " +
                "c.CAM_DEFAUL, c.CAM_AUTINC, c.CAM_PRIKEY, c.CAM_TIPOPE " +
                "FROM scrger g JOIN scrcam c ON c.CAM_CODSCR = g.SCR_CODIGO WHERE (@v = '' OR g.SCR_VERSAO = @v) AND (@r IS NULL OR g.SCR_CODVPL = @r) " +
                "ORDER BY g.SCR_CODVPL, g.SCR_NOMTAB, c.CAM_ORDCAM, c.CAM_NOMCAM", conn);
            cmd.Parameters.AddWithValue("@v", ddlVersion ?? "");
            cmd.Parameters.AddWithValue("@r", requirement.HasValue ? requirement.Value : DBNull.Value);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            var list = new List<DiarioField>();
            string S(int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i)) ?? "";
            int N(int i) => r.IsDBNull(i) ? 0 : Convert.ToInt32(r.GetValue(i));
            while (await r.ReadAsync(ct))
                list.Add(new DiarioField(N(0), S(1), S(3), S(4).Length > 0 ? S(4) : null, S(5), S(6), N(7) == 1, S(8), N(9) == 1, N(10) == 1, N(11), N(2)));
            return list;
        }
        catch (MySqlException ex) { throw new InvalidOperationException("campos dos requisitos: " + ex.Message, ex); }
    }
}

/// <summary>Compara os campos novos dos requisitos com o banco modelo e monta o ALTER TABLE (igual ao do Diario). Nunca executa nada.</summary>
public static class DiarioChecker
{
    private static readonly HashSet<string> IntTypes = new(StringComparer.OrdinalIgnoreCase) { "TINYINT", "SMALLINT", "MEDIUMINT", "INT", "BIGINT" };

    /// <summary>Texto do campo como o Diario gera: tipo(tamanho) NOT NULL DEFAULT ... AUTO_INCREMENT.</summary>
    public static string Definition(DiarioField f)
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

    public static string Command(DiarioField f) => f.Op switch
    {
        DiarioField.OpNew => $"ALTER TABLE {f.Table} ADD {f.Column} {Definition(f)};",
        DiarioField.OpRename => $"ALTER TABLE {f.Table} CHANGE {f.OldName} {f.Column} {Definition(f)};",
        DiarioField.OpEdit => $"ALTER TABLE {f.Table} MODIFY {f.Column} {Definition(f)};",
        DiarioField.OpRemove => $"ALTER TABLE {f.Table} DROP {f.Column};",
        _ => ""
    };

    public static List<DiarioFieldCheck> Check(IEnumerable<DiarioField> fields, DbSchema schema)
    {
        var result = new List<DiarioFieldCheck>();
        foreach (var f in fields)
        {
            var cmd = Command(f);
            if (f.Op is not (DiarioField.OpNew or DiarioField.OpRename)) { result.Add(new(f, DiarioState.NotChecked, cmd)); continue; }
            if (!schema.Tables.TryGetValue(f.Table, out var cols)) { result.Add(new(f, DiarioState.TableAbsent, cmd)); continue; }
            result.Add(new(f, cols.ContainsKey(f.Column) ? DiarioState.Exists : DiarioState.Missing, cmd));
        }
        return result;
    }

    public static string Summary(IReadOnlyList<DiarioFieldCheck> c, string scope, string database)
    {
        var missing = c.Where(x => x.State == DiarioState.Missing).ToList();
        var absent = c.Where(x => x.State == DiarioState.TableAbsent).ToList();
        var reqs = c.Select(x => x.Field.Requirement).Distinct().Count();
        var sb = new StringBuilder();
        sb.Append($"{scope} do Diário: {reqs} requisito(s) com alteração de campos ({c.Count} campo(s)).\r\n\r\n");
        sb.Append($"No banco {database}:\r\n");
        sb.Append($"• {missing.Count} campo(s) novo(s) faltam ({missing.Select(x => x.Field.Requirement).Distinct().Count()} requisito(s))\r\n");
        sb.Append($"• {absent.Count} campo(s) em tabela que não existe no banco\r\n");
        sb.Append($"• {c.Count(x => x.State == DiarioState.Exists)} já existem\r\n");
        var other = c.Count(x => x.State == DiarioState.NotChecked);
        if (other > 0) sb.Append($"• {other} alteração(ões) de campo existente (editar/remover) não são conferidas\r\n");
        return sb.ToString();
    }

    /// <summary>Comandos para copiar: o que falta, por requisito. So gera texto: nada e executado.</summary>
    public static string Commands(IReadOnlyList<DiarioFieldCheck> c, string scope, string database)
    {
        var sb = new StringBuilder();
        sb.Append($"-- Campos dos requisitos ({scope}, Diário) que faltam no banco {database}.\r\n");
        sb.Append("-- Gerado pelo Monitor SVN a partir do dicionário de DDL do Diário. Revise antes de rodar: o app nunca executa nada no banco.\r\n\r\n");
        foreach (var g in c.Where(x => x.State is DiarioState.Missing or DiarioState.TableAbsent).GroupBy(x => x.Field.Requirement).OrderBy(g => g.Key))
        {
            sb.Append($"-- ===== Requisito {g.Key} =====\r\n");
            foreach (var x in g)
            {
                if (x.State == DiarioState.TableAbsent)
                    sb.Append($"-- A tabela {x.Field.Table} não existe no banco: o campo {x.Field.Column} entra no CREATE TABLE do requisito.\r\n-- {x.Command}\r\n");
                else sb.Append(x.Command).Append("\r\n");
            }
            sb.Append("\r\n");
        }
        return sb.ToString();
    }
}
