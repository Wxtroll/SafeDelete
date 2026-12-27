using Microsoft.Data.SqlClient;

namespace SafeDelete.Core;

/// <summary>Consultas de solo lectura sobre la estructura de la base.</summary>
public static class DatabaseReader
{
    // sys.tables lista las tablas de usuario; sys.schemas da el esquema (por ejemplo, dbo).
    // is_ms_shipped = 0 descarta las tablas internas de SQL Server.
    private const string ListTablesSql = """
        SELECT s.name AS SchemaName, t.name AS TableName
        FROM sys.tables AS t
        JOIN sys.schemas AS s ON s.schema_id = t.schema_id
        WHERE t.is_ms_shipped = 0
        ORDER BY s.name, t.name;
        """;

    public static async Task<IReadOnlyList<TableInfo>> ListTablesAsync(
        string connectionString, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = new SqlCommand(ListTablesSql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var tables = new List<TableInfo>();
        while (await reader.ReadAsync(cancellationToken))
            tables.Add(new TableInfo(reader.GetString(0), reader.GetString(1)));

        return tables;
    }
}
