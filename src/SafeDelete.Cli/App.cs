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
            // Prepare no toca el servidor: así el finally limpia también si el BACKUP se corta a la mitad.
            var copy = DatabaseCopy.Prepare(connectionString);
            int exitCode;
            try
            {
                await copy.CopyAsync(cancellationToken);
                output.WriteLine($"Copia: {copy.Name}");

                // 4. Simular el DELETE en la copia, con ROLLBACK.
                var foreignKeys = await DatabaseReader.ListForeignKeysAsync(copy.ConnectionString, cancellationToken);
                var result = await DeleteSimulator.RunAsync(copy, args[0], validation, target, foreignKeys, cancellationToken);
                exitCode = Report(result, output);
            }
            catch (Exception) when (cancellationToken.IsCancellationRequested)
            {
                // Al cancelar a mitad del BACKUP, SQL Server lo reporta como su propio error (3204).
                error.WriteLine("Cancelado por el usuario.");
                exitCode = ExitError;
            }
            catch (Exception ex) when (Describe(ex) is { } message)
            {
                // El error se escribe aquí, antes de limpiar, para que salga en orden.
                error.WriteLine(message);
                exitCode = ExitError;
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
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            error.WriteLine("Cancelado por el usuario.");
            return ExitError;
        }
        catch (Exception ex) when (Describe(ex) is { } message)
        {
            error.WriteLine(message);
            return ExitError;
        }
    }

    // Errores de conexión: servidor apagado, puerto equivocado, nombre que no existe, tiempo agotado.
    private static readonly HashSet<int> NetworkErrors = [-2, 2, 35, 40, 53, 10060, 10061, 11001];

    // Errores de BACKUP/RESTORE: sin permiso, carpeta inaccesible o sin espacio.
    private static readonly HashSet<int> BackupErrors = [262, 3201, 3202, 3257, 3634];

    /// <summary>
    /// Convierte los errores esperados en un mensaje claro en español.
    /// Devuelve null si el error es inesperado, para que no se oculte.
    /// </summary>
    private static string? Describe(Exception ex) => ex switch
    {
        OperationCanceledException => "Cancelado por el usuario.",
        InvalidOperationException => $"Error: {ex.Message}",
        ArgumentException => $"Error: la cadena de conexión no es válida. {ex.Message}",
        SqlException sql => DescribeSql(sql) + Environment.NewLine + $"  (SQL Server {sql.Number}: {sql.Message})",
        _ => null,
    };

    private static string DescribeSql(SqlException ex)
    {
        var numbers = ex.Errors.Cast<SqlError>().Select(e => e.Number).ToHashSet();
        string? Quoted() => System.Text.RegularExpressions.Regex.Match(ex.Message, "'([^']+)'") is { Success: true } m
            ? m.Groups[1].Value : null;

        // 4060 va antes que 18456: si la base no existe, SQL Server manda los dos errores juntos.
        if (numbers.Contains(4060))
            return "Error: la base indicada en la cadena de conexión no existe o no tienes acceso.";
        if (numbers.Contains(18456))
            return "Error: usuario o contraseña incorrectos.";
        if (numbers.Overlaps(NetworkErrors))
            return "Error: no se pudo conectar al servidor. ¿Está encendido? Revisa el servidor y el puerto de la cadena.";
        if (numbers.Overlaps(BackupErrors))
            return "Error: no se pudo crear la copia. Hace falta permiso para BACKUP y RESTORE, y espacio en la carpeta de respaldos.";
        if (numbers.Contains(207))
            return $"Error: la columna {Quoted()} no existe.";
        if (numbers.Contains(208))
            return $"Error: la tabla o vista {Quoted()} no existe.";
        return "Error de SQL Server.";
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
        output.WriteLine($"{"Tabla".PadRight(width)}  {"Antes",10}  {"Después",10}  {"Borradas",10}  {"Modificadas",11}");
        foreach (var count in result.Counts)
            output.WriteLine(
                $"{count.Table.ToString().PadRight(width)}  {count.Before,10}  {count.After,10}  {count.Deleted,10}  {count.Modified,11}");
        output.WriteLine();
        output.WriteLine($"Filas borradas: {result.Counts.Sum(c => c.Deleted)}. Filas modificadas por SET NULL: {result.Counts.Sum(c => c.Modified)}.");
        output.WriteLine("Todo se deshizo con ROLLBACK.");
        return ExitOk;
    }
}
