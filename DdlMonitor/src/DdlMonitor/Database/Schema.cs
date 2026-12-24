using DdlMonitor.Configuration;
using MySqlConnector;

namespace DdlMonitor.Database;

public sealed record IndexInfo(bool Unique, IReadOnlyList<string> Columns);

public sealed class TableInfo
{
    /// <summary>Coluna (MAIUSCULA) -> COLUMN_TYPE em minusculas (ex.: "int(11) unsigned").</summary>
    public Dictionary<string, string> Columns { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, IndexInfo> Indexes { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Parte do schema de um banco: so as tabelas pedidas que existem.</summary>
public sealed class DbSchema
{
    public Dictionary<string, TableInfo> Tables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public TableInfo? Find(string table) => Tables.TryGetValue(table, out var t) ? t : null;
}

public sealed class SchemaException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Acesso somente-leitura ao information_schema. Atras de interface para os testes usarem um falso.</summary>
public interface ISchemaInspector
{
    Task<DbSchema> LoadAsync(string database, IReadOnlyCollection<string> tables, CancellationToken ct);
}

public sealed class MySqlSchemaInspector(MySqlOptions options) : ISchemaInspector
{
    private const int Chunk = 200;

    public async Task<DbSchema> LoadAsync(string database, IReadOnlyCollection<string> tables, CancellationToken ct)
    {
        var schema = new DbSchema();
        try
        {
            var cs = new MySqlConnectionStringBuilder
            {
                Server = options.Host, Port = (uint)options.Port, UserID = options.User, Password = options.Password,
                ConnectionTimeout = 10, DefaultCommandTimeout = 120, Pooling = false, SslMode = MySqlSslMode.Preferred,
            }.ConnectionString;
            await using var conn = new MySqlConnection(cs);
            await conn.OpenAsync(ct);
            await using (var ro = new MySqlCommand("SET SESSION TRANSACTION READ ONLY", conn))
                await ro.ExecuteNonQueryAsync(ct);

            await using (var c = new MySqlCommand("SELECT COUNT(*) FROM information_schema.SCHEMATA WHERE SCHEMA_NAME = @s", conn))
            {
                c.Parameters.AddWithValue("@s", database);
                if (Convert.ToInt64(await c.ExecuteScalarAsync(ct)) == 0)
                    throw new SchemaException($"O banco modelo {database} nao existe no servidor {options.Host}:{options.Port}.");
            }

            foreach (var chunk in tables.Select(t => t.ToUpperInvariant()).Distinct().Chunk(Chunk))
            {
                var inList = string.Join(",", chunk.Select((_, i) => "@t" + i));
                MySqlCommand Cmd(string select)
                {
                    var c = new MySqlCommand($"{select} WHERE TABLE_SCHEMA = @s AND TABLE_NAME IN ({inList})", conn);
                    c.Parameters.AddWithValue("@s", database);
                    for (int i = 0; i < chunk.Length; i++) c.Parameters.AddWithValue("@t" + i, chunk[i]);
                    return c;
                }

                await using (var c = Cmd("SELECT TABLE_NAME FROM information_schema.TABLES"))
                await using (var r = await c.ExecuteReaderAsync(ct))
                    while (await r.ReadAsync(ct)) schema.Tables[r.GetString(0).ToUpperInvariant()] = new TableInfo();

                await using (var c = Cmd("SELECT TABLE_NAME, COLUMN_NAME, COLUMN_TYPE FROM information_schema.COLUMNS"))
                await using (var r = await c.ExecuteReaderAsync(ct))
                    while (await r.ReadAsync(ct))
                        if (schema.Find(r.GetString(0)) is { } t)
                            t.Columns[r.GetString(1).ToUpperInvariant()] = (r.IsDBNull(2) ? "" : r.GetString(2)).ToLowerInvariant();

                var idx = new Dictionary<(string T, string I), (bool U, List<string> C)>();
                await using (var c = Cmd("SELECT TABLE_NAME, INDEX_NAME, NON_UNIQUE, COLUMN_NAME, SEQ_IN_INDEX FROM information_schema.STATISTICS"))
                await using (var r = await c.ExecuteReaderAsync(ct))
                {
                    var rows = new List<(string T, string I, bool U, string C, int S)>();
                    while (await r.ReadAsync(ct))
                        rows.Add((r.GetString(0).ToUpperInvariant(), r.GetString(1).ToUpperInvariant(),
                            Convert.ToInt32(r.GetValue(2)) == 0, r.IsDBNull(3) ? "" : r.GetString(3).ToUpperInvariant(), Convert.ToInt32(r.GetValue(4))));
                    foreach (var g in rows.GroupBy(x => (x.T, x.I)))
                        schema.Find(g.Key.T)?.Indexes.TryAdd(g.Key.I, new IndexInfo(g.First().U, g.OrderBy(x => x.S).Select(x => x.C).ToList()));
                }
            }
            return schema;
        }
        catch (MySqlException ex)
        {
            throw new SchemaException($"MySQL {options.Host}:{options.Port} (banco {database}): {ex.Message}", ex);
        }
    }
}
