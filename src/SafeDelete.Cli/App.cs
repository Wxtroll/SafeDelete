using Microsoft.Data.SqlClient;
using SafeDelete.Core;

namespace SafeDelete.Cli;

/// <summary>
/// Lógica de la terminal. Recibe los argumentos, la cadena de conexión y dónde escribir,
/// en lugar de leerlos directamente, para poder probarla sin una consola real.
/// </summary>
public static class App
{
    public const string ConnectionVariable = "SAFEDELETE_CONNECTION";

    public const int ExitOk = 0;
    public const int ExitError = 1;
    public const int ExitBlocked = 2;

    public static async Task<int> RunAsync(string[] args, string? connectionString, TextWriter output, TextWriter error,
        CancellationToken cancellationToken = default)
    {
        if (args.Length != 1)
        {
            error.WriteLine("Uso: safedelete \"DELETE FROM Tabla WHERE ...\"");
            return ExitError;
        }

        // 1. Validar la entrada antes de conectarse a nada.
        var validation = DeleteValidator.Validate(args[0]);
        if (!validation.IsValid)
        {
            error.WriteLine($"Instrucción rechazada: {validation.Error}");
            return ExitError;
        }

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            error.WriteLine($"Error: falta la variable de entorno {ConnectionVariable} con la cadena de conexión.");
            return ExitError;
        }

        try
        {
            // 2. Comprobar que la tabla existe en la base (solo lectura).
            var database = new SqlConnectionStringBuilder(connectionString).InitialCatalog;
            var tables = await DatabaseReader.ListTablesAsync(connectionString, cancellationToken);
            // SQL Server normalmente no distingue mayúsculas en los nombres: "medicos" es la tabla Medicos.
            var written = validation.Target!;
            var target = tables.FirstOrDefault(t =>
                string.Equals(t.Schema, written.Schema, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(t.Name, written.Name, StringComparison.OrdinalIgnoreCase));
            if (target == null)
            {
                error.WriteLine($"Error: la tabla {written} no existe en la base {database}.");
                return ExitError;
            }

            output.WriteLine($"Base:  {database}");
            output.WriteLine($"Tabla: {target}");
            if (!validation.HasWhere)
                output.WriteLine($"ADVERTENCIA: el DELETE no tiene WHERE. Afectaría todas las filas de {target}.");
            output.WriteLine("Instrucción válida.");

            // 3. Crear la copia. El finally garantiza que se borre aunque haya un error o se cancele.
            output.WriteLine("Creando copia de la base...");
            var copy = await DatabaseCopy.CreateAsync(connectionString, cancellationToken);
            int exitCode;
            try
            {
                output.WriteLine($"Copia: {copy.Name}");

                // 4. Simular el DELETE en la copia, con ROLLBACK.
                var foreignKeys = await DatabaseReader.ListForeignKeysAsync(copy.ConnectionString, cancellationToken);
                var result = await DeleteSimulator.RunAsync(copy, args[0], validation, target, foreignKeys, cancellationToken);
                exitCode = Report(result, output);
            }
            finally
            {
                await copy.DisposeAsync();
                if (copy.CleanupProblems.Count == 0)
                    output.WriteLine("Copia y respaldo eliminados.");
                else
                    foreach (var problem in copy.CleanupProblems)
                        error.WriteLine($"ADVERTENCIA: {problem}");
            }

            return exitCode;
        }
        catch (OperationCanceledException)
        {
            error.WriteLine("Cancelado por el usuario.");
            return ExitError;
        }
        catch (InvalidOperationException ex)
        {
            error.WriteLine($"Error: {ex.Message}");
            return ExitError;
        }
        catch (ArgumentException ex)
        {
            // La cadena de conexión tiene un formato inválido.
            error.WriteLine($"Error: la cadena de conexión no es válida. {ex.Message}");
            return ExitError;
        }
        catch (SqlException ex)
        {
            error.WriteLine($"Error de SQL Server: {ex.Message}");
            return ExitError;
        }
    }

    private static int Report(SimulationResult result, TextWriter output)
    {
        output.WriteLine();
        foreach (var warning in result.Warnings)
            output.WriteLine($"AVISO: {warning}");
        if (result.Warnings.Count > 0)
            output.WriteLine();

        if (result.Blocked is { } block)
        {
            output.WriteLine("BLOQUEADO: una relación impide el DELETE. No se borraría nada.");
            if (block.ForeignKey is { } fk)
                output.WriteLine($"Relación: {block.ConstraintName}  ({fk.Child}.{fk.ChildColumn} -> {fk.Parent}.{fk.ParentColumn}, {fk.OnDelete})");
            else
                output.WriteLine($"Relación: {block.ConstraintName}");
            output.WriteLine(block.BlockingRows is { } rows
                ? $"Filas que lo impiden: {rows} en {block.ForeignKey!.Child}"
                : $"Detalle de SQL Server: {block.Message}");
            return ExitBlocked;
        }

        var width = Math.Max(5, result.Counts.Max(c => c.Table.ToString().Length));
        output.WriteLine($"{"Tabla".PadRight(width)}  {"Antes",10}  {"Después",10}  {"Borradas",10}");
        foreach (var count in result.Counts)
            output.WriteLine($"{count.Table.ToString().PadRight(width)}  {count.Before,10}  {count.After,10}  {count.Deleted,10}");
        output.WriteLine();
        output.WriteLine($"Total de filas que se borrarían: {result.Counts.Sum(c => c.Deleted)}. Todo se deshizo con ROLLBACK.");
        return ExitOk;
    }
}
