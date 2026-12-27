using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace SafeDelete.Core;

/// <summary>
/// Filas de una tabla antes y después del DELETE simulado.
/// Modified: filas que no se borran pero quedan con una columna en NULL (ON DELETE SET NULL).
/// </summary>
public sealed record TableCount(TableInfo Table, long Before, long After, long Modified = 0)
{
    public long Deleted => Before - After;
}

/// <summary>La relación que impidió el DELETE y cuántas filas hijas lo bloquean.</summary>
public sealed record BlockInfo(string ConstraintName, ForeignKeyInfo? ForeignKey, long? BlockingRows, string Message);

public sealed record SimulationResult(
    IReadOnlyList<TableCount> Counts,
    BlockInfo? Blocked,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Ejecuta el DELETE en la copia, dentro de una transacción que siempre termina en ROLLBACK,
/// y cuenta cuántas filas desaparecerían de cada tabla afectada.
/// </summary>
public static class DeleteSimulator
{
    private const int LongTimeoutSeconds = 600;
    private const int ForeignKeyConflict = 547;

    public static async Task<SimulationResult> RunAsync(
        DatabaseCopy copy,
        string deleteSql,
        DeleteValidation validation,
        TableInfo target,
        IReadOnlyList<ForeignKeyInfo> foreignKeys,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await copy.OpenVerifiedConnectionAsync(cancellationToken);

        var affected = DependencyGraph.FindAffectedTables(target, foreignKeys);
        var warnings = new List<string>();

        // 1. Triggers: avisar de los que hay y abortar si alguno puede salir de la copia.
        warnings.AddRange(await CheckTriggersAsync(connection, affected, cancellationToken));

        var affectedSet = affected.ToHashSet();
        var active = foreignKeys.Where(fk => !fk.IsDisabled && affectedSet.Contains(fk.Parent))
            // Una FK de varias columnas aparece una vez por columna: basta con la primera.
            .GroupBy(fk => fk.Name).Select(g => g.First()).ToList();

        // SET DEFAULT cambia valores y no hay una forma simple de contarlo: solo se avisa.
        foreach (var fk in active.Where(fk => fk.OnDelete == DeleteAction.SetDefault))
            warnings.Add($"{fk.Child}.{fk.ChildColumn} puede quedar en su valor por defecto ({fk.Name}). El conteo no lo muestra.");

        // SET NULL: se cuentan las filas con la columna en NULL antes y después; la diferencia son las modificadas.
        var setNull = active.Where(fk => fk.OnDelete == DeleteAction.SetNull).ToList();
        var nullsBefore = new Dictionary<ForeignKeyInfo, long>();
        foreach (var fk in setNull)
            nullsBefore[fk] = await CountNullsAsync(connection, null, fk, cancellationToken);

        // 2. Filas antes.
        var before = new Dictionary<TableInfo, long>();
        foreach (var table in affected)
            before[table] = await CountAsync(connection, null, table, cancellationToken);

        // 3. DELETE dentro de una transacción. El ROLLBACK va en finally: corre siempre.
        var transaction = connection.BeginTransaction();
        try
        {
            // La comprobación de DB_NAME() va en el mismo lote, justo antes del DELETE.
            await using (var command = new SqlCommand(
                "IF DB_NAME() <> @copy THROW 50000, N'La conexión no está en la copia. Se aborta.', 1;\n" + deleteSql,
                connection, transaction) { CommandTimeout = LongTimeoutSeconds })
            {
                command.Parameters.AddWithValue("@copy", copy.Name);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            var modified = affected.ToDictionary(t => t, _ => 0L);
            foreach (var fk in setNull)
            {
                var nullsAfter = await CountNullsAsync(connection, transaction, fk, cancellationToken);
                // Si además se borraron filas que ya tenían NULL, la diferencia podría ser negativa.
                modified[fk.Child] += Math.Max(0, nullsAfter - nullsBefore[fk]);
            }

            var counts = new List<TableCount>();
            foreach (var table in affected)
                counts.Add(new TableCount(table, before[table],
                    await CountAsync(connection, transaction, table, cancellationToken), modified[table]));

            return new SimulationResult(counts, null, warnings);
        }
        catch (SqlException ex) when (ex.Number == ForeignKeyConflict)
        {
            // Primero deshacer, después investigar qué filas bloquean.
            Rollback(transaction);
            var block = await DescribeBlockAsync(connection, ex.Message, validation, target, foreignKeys, cancellationToken);
            var counts = affected.Select(t => new TableCount(t, before[t], before[t])).ToList();
            return new SimulationResult(counts, block, warnings);
        }
        finally
        {
            Rollback(transaction);
            await transaction.DisposeAsync();
        }
    }

    private static void Rollback(SqlTransaction transaction)
    {
        // Si SQL Server ya deshizo la transacción por el error, Connection es null.
        if (transaction.Connection != null)
            transaction.Rollback();
    }

    private static async Task<List<string>> CheckTriggersAsync(
        SqlConnection connection, IReadOnlyList<TableInfo> affected, CancellationToken cancellationToken)
    {
        // Se revisan TODOS los triggers activos de la base: uno puede modificar tablas fuera de la lista.
        const string sql = """
            SELECT OBJECT_SCHEMA_NAME(t.parent_id), OBJECT_NAME(t.parent_id), t.name, m.definition
            FROM sys.triggers AS t
            LEFT JOIN sys.sql_modules AS m ON m.object_id = t.object_id
            WHERE t.parent_class = 1 AND t.is_disabled = 0
            ORDER BY 1, 2, 3;
            """;
        var triggers = new List<(TableInfo Table, string Name, string? Definition)>();
        await using (var command = new SqlCommand(sql, connection))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            while (await reader.ReadAsync(cancellationToken))
                triggers.Add((new TableInfo(reader.GetString(0), reader.GetString(1)), reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3)));

        foreach (var (table, name, definition) in triggers)
        {
            // WITH ENCRYPTION: SQL Server no deja leer el código.
            if (definition == null)
                throw new InvalidOperationException($"El trigger {name} de {table} está cifrado y no se puede revisar. Se aborta.");
            var problems = DeleteValidator.FindExternalReferences(definition);
            if (problems.Count > 0)
                throw new InvalidOperationException($"El trigger {name} de {table} podría salir de la copia: {problems[0]} Se aborta.");
        }

        var affectedSet = affected.ToHashSet();
        return triggers.Where(t => affectedSet.Contains(t.Table))
            .Select(t => $"{t.Table} tiene el trigger {t.Name}. Se ejecutará en la copia y sus cambios también se deshacen.")
            .ToList();
    }

    private static async Task<BlockInfo> DescribeBlockAsync(
        SqlConnection connection, string message, DeleteValidation validation, TableInfo target,
        IReadOnlyList<ForeignKeyInfo> foreignKeys, CancellationToken cancellationToken)
    {
        // El mensaje de SQL Server trae el nombre de la restricción entre comillas dobles.
        var match = Regex.Match(message, "\"([^\"]+)\"");
        var constraint = match.Success ? match.Groups[1].Value : "(desconocida)";
        var columns = foreignKeys.Where(fk => fk.Name == constraint).ToList();
        var fk = columns.FirstOrDefault();

        // Solo se cuentan las filas hijas si la relación apunta directo a la tabla del DELETE.
        // Si el bloqueo ocurre más abajo de una cascada, se informa la relación sin conteo.
        long? blocking = null;
        if (fk != null && fk.Parent == target && (validation.WhereText != null || !validation.HasWhere))
        {
            // Filas de la hija que apuntan a alguna fila que el WHERE iba a borrar.
            var join = string.Join(" AND ", columns.Select(c =>
                $"{Quote(target)}.{QuoteName(c.ParentColumn)} = [__hija].{QuoteName(c.ChildColumn)}"));
            // La condición va entre paréntesis para que un OR del usuario no cambie el sentido del AND.
            var condition = validation.WhereText == null ? "" : $"({validation.WhereText}) AND ";
            var sql = $"""
                SELECT COUNT_BIG(*) FROM {Quote(fk.Child)} AS [__hija]
                WHERE EXISTS (SELECT 1 FROM {Quote(target)} WHERE {condition}({join}));
                """;
            await using var command = new SqlCommand(sql, connection) { CommandTimeout = LongTimeoutSeconds };
            blocking = (long)(await command.ExecuteScalarAsync(cancellationToken))!;
        }

        return new BlockInfo(constraint, fk, blocking, message);
    }

    private static async Task<long> CountAsync(SqlConnection connection, SqlTransaction? transaction, TableInfo table,
        CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand($"SELECT COUNT_BIG(*) FROM {Quote(table)};", connection, transaction)
        {
            CommandTimeout = LongTimeoutSeconds
        };
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static async Task<long> CountNullsAsync(SqlConnection connection, SqlTransaction? transaction,
        ForeignKeyInfo fk, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            $"SELECT COUNT_BIG(*) FROM {Quote(fk.Child)} WHERE {QuoteName(fk.ChildColumn)} IS NULL;", connection, transaction)
        {
            CommandTimeout = LongTimeoutSeconds
        };
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    // Igual que QUOTENAME: corchetes y ] duplicado, para que ningún nombre rompa la consulta.
    private static string QuoteName(string name) => "[" + name.Replace("]", "]]") + "]";
    private static string Quote(TableInfo table) => $"{QuoteName(table.Schema)}.{QuoteName(table.Name)}";
}
