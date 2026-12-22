using MySqlConnector;

namespace MonitorSVN.Services;

/// <summary>Leitura da estrutura de um MySQL. So executa SELECT/SHOW: nunca altera nada no servidor.</summary>
public static class MySqlSchema
{
    private static readonly HashSet<string> SystemDatabases = new(StringComparer.OrdinalIgnoreCase)
        { "information_schema", "mysql", "performance_schema", "sys" };

    private static string ConnectionString(string host, int port, string user, string password) =>
        new MySqlConnectionStringBuilder
        {
            Server = host.Trim(),
            Port = (uint)port,
            UserID = user.Trim(),
            Password = password,
            ConnectionTimeout = 10,
            DefaultCommandTimeout = 120,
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
        await using var cmd = new MySqlCommand(
            "SELECT TABLE_NAME, COLUMN_NAME, COLUMN_TYPE FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = @db", conn);
        cmd.Parameters.AddWithValue("@db", database);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var schema = new DbSchema();
        while (await reader.ReadAsync(ct))
            schema.Add(reader.GetString(0), reader.GetString(1), reader.GetString(2));
        await reader.CloseAsync();

        async Task Query(string sql, Action<MySqlDataReader> each)
        {
            await using var q = new MySqlCommand(sql, conn);
            q.Parameters.AddWithValue("@db", database);
            await using var r = await q.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) each(r);
        }
        static string? Str(MySqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

        await Query("SELECT DISTINCT TABLE_NAME, INDEX_NAME FROM information_schema.STATISTICS WHERE TABLE_SCHEMA = @db",
            r => schema.AddIndex(r.GetString(0), r.GetString(1)));
        await Query("SELECT ROUTINE_NAME, ROUTINE_TYPE, ROUTINE_DEFINITION FROM information_schema.ROUTINES WHERE ROUTINE_SCHEMA = @db",
            r => schema.AddObject(r.GetString(1), r.GetString(0), Str(r, 2)));
        await Query("SELECT TRIGGER_NAME, ACTION_STATEMENT FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA = @db",
            r => schema.AddObject("TRIGGER", r.GetString(0), Str(r, 1)));
        await Query("SELECT TABLE_NAME FROM information_schema.VIEWS WHERE TABLE_SCHEMA = @db",
            r => schema.AddObject("VIEW", r.GetString(0), null));
        return schema;
    }
}
