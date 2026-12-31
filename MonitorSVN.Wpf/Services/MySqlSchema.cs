using MySqlConnector;

namespace MonitorSVN.Services;

/// <summary>Leitura da estrutura de um MySQL. So executa SELECT/SHOW: nunca altera nada no servidor.</summary>
public static class MySqlSchema
{
    private static readonly HashSet<string> SystemDatabases = new(StringComparer.OrdinalIgnoreCase)
        { "information_schema", "mysql", "performance_schema", "sys" };

    internal static string ConnectionStringFor(string host, int port, string user, string password, string database) =>
        new MySqlConnectionStringBuilder(ConnectionString(host, port, user, password)) { Database = database }.ConnectionString;

    private static string ConnectionString(string host, int port, string user, string password) =>
        new MySqlConnectionStringBuilder
        {
            Server = host.Trim(),
            Port = (uint)port,
            UserID = user.Trim(),
            Password = password,
            ConnectionTimeout = 10,
            DefaultCommandTimeout = 600,
            Pooling = false,
            SslMode = MySqlSslMode.Preferred
        }.ConnectionString;

    public static async Task<List<string>> ListDatabasesAsync(string host, int port, string user, string password, CancellationToken ct)
    {
        await using var conn = new MySqlConnection(ConnectionString(host, port, user, password));
        await conn.OpenAsync(ct);
        await using var cmd = new MySqlCommand("SHOW DATABASES", conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<string>();
        while (await reader.ReadAsync(ct))
        {
            var name = reader.GetString(0);
            if (!SystemDatabases.Contains(name)) list.Add(name);
        }
        return list.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static async Task<DbSchema> LoadAsync(string host, int port, string user, string password, string database, CancellationToken ct)
    {
        await using var conn = new MySqlConnection(ConnectionString(host, port, user, password));
        await conn.OpenAsync(ct);
        var schema = new DbSchema();
        try
        {
            await using var cmd = new MySqlCommand(
                "SELECT TABLE_NAME, COLUMN_NAME, COLUMN_TYPE, IS_NULLABLE, COLUMN_DEFAULT FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = @db ORDER BY TABLE_NAME, ORDINAL_POSITION", conn);
            cmd.Parameters.AddWithValue("@db", database);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                schema.Add(reader.GetString(0), reader.GetString(1), reader.GetString(2));
                schema.AddMeta(reader.GetString(0), reader.GetString(1), reader.GetString(3) == "YES", reader.IsDBNull(4) ? null : reader.GetString(4));
            }
        }
        catch (MySqlException ex)
        {
            throw new InvalidOperationException($"colunas: {ex.Message}", ex);
        }

        async Task Query(string step, string sql, Action<MySqlDataReader> each)
        {
            try
            {
                await using var q = new MySqlCommand(sql, conn);
                q.Parameters.AddWithValue("@db", database);
                await using var r = await q.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) each(r);
            }
            catch (MySqlException ex)
            {
                // diz qual consulta falhou: em servidor grande uma delas pode demorar mais que as outras
                throw new InvalidOperationException($"{step}: {ex.Message}", ex);
            }
        }
        static string? Str(MySqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

        // indices e colunas da PRIMARY na mesma consulta (antes eram duas leituras da STATISTICS)
        await Query("índices", "SELECT TABLE_NAME, INDEX_NAME, COLUMN_NAME FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = @db ORDER BY TABLE_NAME, INDEX_NAME, SEQ_IN_INDEX",
            r =>
            {
                schema.AddIndex(r.GetString(0), r.GetString(1));
                var col = Str(r, 2) ?? "(expressão)";
                schema.AddIndexColumn(r.GetString(0), r.GetString(1), col);
                if (r.GetString(1) == "PRIMARY") schema.AddPrimaryKeyColumn(r.GetString(0), col);
            });
        await Query("constraints", "SELECT TABLE_NAME, CONSTRAINT_NAME, CONSTRAINT_TYPE FROM information_schema.TABLE_CONSTRAINTS WHERE TABLE_SCHEMA = @db",
            r => schema.AddConstraint(r.GetString(0), r.GetString(1), r.GetString(2)));

        // regras ON UPDATE/ON DELETE lidas a parte e juntadas aqui: o JOIN entre as duas views do
        // information_schema e o que estourava o tempo em bancos com muitas tabelas
        var rules = new Dictionary<(string Table, string Name), (string Update, string Delete)>();
        await Query("regras das chaves estrangeiras", "SELECT TABLE_NAME, CONSTRAINT_NAME, UPDATE_RULE, DELETE_RULE FROM information_schema.REFERENTIAL_CONSTRAINTS WHERE CONSTRAINT_SCHEMA = @db",
            r => rules[(r.GetString(0), r.GetString(1))] = (r.GetString(2), r.GetString(3)));
        await Query("chaves estrangeiras", "SELECT TABLE_NAME, CONSTRAINT_NAME, COLUMN_NAME, REFERENCED_TABLE_NAME, REFERENCED_COLUMN_NAME FROM information_schema.KEY_COLUMN_USAGE " +
                    "WHERE TABLE_SCHEMA = @db AND REFERENCED_TABLE_NAME IS NOT NULL ORDER BY TABLE_NAME, CONSTRAINT_NAME, ORDINAL_POSITION",
            r =>
            {
                var (upd, del) = rules.TryGetValue((r.GetString(0), r.GetString(1)), out var rule) ? rule : ("NO ACTION", "NO ACTION");
                schema.AddForeignKeyColumn(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), upd, del);
            });
        await Query("procedures e funções", "SELECT ROUTINE_NAME, ROUTINE_TYPE, ROUTINE_DEFINITION FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = @db",
            r => schema.AddObject(r.GetString(1), r.GetString(0), Str(r, 2)));
        await Query("triggers", "SELECT TRIGGER_NAME, ACTION_STATEMENT FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = @db",
            r => schema.AddObject("TRIGGER", r.GetString(0), Str(r, 1)));
        await Query("views", "SELECT TABLE_NAME FROM information_schema.VIEWS WHERE TABLE_SCHEMA = @db",
            r => schema.AddObject("VIEW", r.GetString(0), null));
        return schema;
    }
}

/// <summary>
/// Consultas de dados para conferir INSERT/UPDATE/DELETE. So SELECT, e a sessao e aberta como somente leitura
/// (SET SESSION TRANSACTION READ ONLY): o servidor recusa qualquer escrita. Uma conexao por thread de trabalho.
/// </summary>
public sealed class MySqlProbe : IDisposable
{
    private readonly string _connectionString;
    private readonly CancellationToken _ct;
    private readonly ThreadLocal<MySqlConnection> _connection;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long[]? Values, string? Error)> _cache = new();

    public MySqlProbe(string host, int port, string user, string password, string database, CancellationToken ct)
    {
        _connectionString = MySqlSchema.ConnectionStringFor(host, port, user, password, database);
        _ct = ct;
        _connection = new ThreadLocal<MySqlConnection>(Open, trackAllValues: true);
    }

    private MySqlConnection Open()
    {
        var c = new MySqlConnection(_connectionString);
        c.Open();
        // sql_mode vazio: o servidor le aspas e "\" do mesmo jeito que o SqlGuard (NO_BACKSLASH_ESCAPES e ANSI_QUOTES mudariam isso)
        using var mode = new MySqlCommand("SET SESSION sql_mode = ''", c);
        mode.ExecuteNonQuery();
        using var ro = new MySqlCommand("SET SESSION TRANSACTION READ ONLY", c);
        ro.ExecuteNonQuery();
        return c;
    }

    public (long[]? Values, string? Error) Query(string select)
    {
        if (!SqlGuard.IsReadOnlyQuery(select)) return (null, "só uma consulta SELECT simples é permitida");
        return _cache.GetOrAdd(select, Run);
    }

    private (long[]? Values, string? Error) Run(string select)
    {
        _ct.ThrowIfCancellationRequested();
        try
        {
            using var cmd = new MySqlCommand(select, _connection.Value!) { CommandTimeout = 60 };
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return (null, "sem resultado");
            var values = new long[r.FieldCount];
            for (var i = 0; i < values.Length; i++) values[i] = Convert.ToInt64(r.GetValue(i));
            return (values, null);
        }
        catch (Exception ex) when (ex is MySqlException or InvalidCastException or FormatException or OverflowException or InvalidOperationException)
        {
            return (null, ex.Message);
        }
    }

    public void Dispose()
    {
        foreach (var c in _connection.Values) c.Dispose();
        _connection.Dispose();
    }
}
