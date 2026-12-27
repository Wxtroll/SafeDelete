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

    // Consulta escrita por Moises (Día 2): una fila por cada columna de cada clave foránea.
    private const string ListForeignKeysSql = """
        SELECT
            fk.name AS NombreFK,
            OBJECT_SCHEMA_NAME(fkc.parent_object_id) AS EsquemaHija,
            OBJECT_NAME(fkc.parent_object_id) AS TablaHija,
            COL_NAME(fkc.parent_object_id, fkc.parent_column_id) AS ColumnaHija,
            OBJECT_SCHEMA_NAME(fkc.referenced_object_id) AS EsquemaPadre,
            OBJECT_NAME(fkc.referenced_object_id) AS TablaPadre,
            COL_NAME(fkc.referenced_object_id, fkc.referenced_column_id) AS ColumnaPadre,
            fk.delete_referential_action_desc AS AccionAlBorrar,
            fk.is_disabled AS Deshabilitada
        FROM sys.foreign_keys AS fk
        INNER JOIN sys.foreign_key_columns AS fkc
            ON fkc.constraint_object_id = fk.object_id
        ORDER BY fk.name, fkc.constraint_column_id;
        """;

    public static async Task<IReadOnlyList<ForeignKeyInfo>> ListForeignKeysAsync(
        string connectionString, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = new SqlCommand(ListForeignKeysSql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var foreignKeys = new List<ForeignKeyInfo>();
        while (await reader.ReadAsync(cancellationToken))
        {
            foreignKeys.Add(new ForeignKeyInfo(
                Name: reader.GetString(0),
                Child: new TableInfo(reader.GetString(1), reader.GetString(2)),
                ChildColumn: reader.GetString(3),
                Parent: new TableInfo(reader.GetString(4), reader.GetString(5)),
                ParentColumn: reader.GetString(6),
                OnDelete: ForeignKeyInfo.ParseDeleteAction(reader.GetString(7)),
                IsDisabled: reader.GetBoolean(8)));
        }

        return foreignKeys;
    }
}
