using Microsoft.Data.SqlClient;
using SafeDelete.Core;

namespace SafeDelete.Cli;

/// <summary>
/// Lógica de la terminal. Recibe la cadena de conexión y dónde escribir,
/// en lugar de leerlos directamente, para poder probarla sin una consola real.
/// </summary>
public static class App
{
    public const string ConnectionVariable = "SAFEDELETE_CONNECTION";

    public const int ExitOk = 0;
    public const int ExitError = 1;

    public static async Task<int> RunAsync(string? connectionString, TextWriter output, TextWriter error)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            error.WriteLine($"Error: falta la variable de entorno {ConnectionVariable} con la cadena de conexión.");
            return ExitError;
        }

        try
        {
            var database = new SqlConnectionStringBuilder(connectionString).InitialCatalog;
            var tables = await DatabaseReader.ListTablesAsync(connectionString);

            output.WriteLine($"Base: {database}");
            output.WriteLine($"Tablas: {tables.Count}");
            foreach (var table in tables)
                output.WriteLine($"  {table}");

            var foreignKeys = await DatabaseReader.ListForeignKeysAsync(connectionString);
            output.WriteLine();
            output.WriteLine($"Relaciones: {foreignKeys.Count}");
            foreach (var foreignKey in foreignKeys)
                output.WriteLine($"  {foreignKey}");

            return ExitOk;
        }
        catch (ArgumentException ex)
        {
            // La cadena de conexión tiene un formato inválido.
            error.WriteLine($"Error: la cadena de conexión no es válida. {ex.Message}");
            return ExitError;
        }
        catch (SqlException ex)
        {
            error.WriteLine($"Error al conectar con SQL Server: {ex.Message}");
            return ExitError;
        }
    }
}
