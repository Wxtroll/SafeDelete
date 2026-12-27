using Microsoft.Data.SqlClient;

namespace SafeDelete.Tests;

/// <summary>Solo corre si existe SAFEDELETE_TEST_SQL, con una cadena a un SQL Server de pruebas.</summary>
public sealed class SqlServerFactAttribute : FactAttribute
{
    public const string Variable = "SAFEDELETE_TEST_SQL";

    public SqlServerFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
            Skip = $"Falta {Variable} para las pruebas con SQL Server.";
    }
}

/// <summary>Base de origen desechable, para no depender de ninguna base real.</summary>
internal sealed class TemporarySource : IAsyncDisposable
{
    private const string DefaultSetup = "CREATE TABLE Datos (Id int PRIMARY KEY); INSERT Datos VALUES (1), (2);";

    private readonly string _master;
    public string Name { get; }
    public string ConnectionString { get; }

    private TemporarySource(string master, string name, string connectionString)
    {
        _master = master;
        Name = name;
        ConnectionString = connectionString;
    }

    public static async Task<TemporarySource> CreateAsync(params string[] setup)
    {
        var builder = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(SqlServerFactAttribute.Variable))
        {
            InitialCatalog = "master"
        };
        var master = builder.ConnectionString;
        var name = $"SafeDeleteTestSrc_{Guid.NewGuid():N}";
        await ExecuteAsync(master, $"CREATE DATABASE [{name}];");
        builder.InitialCatalog = name;
        var source = new TemporarySource(master, name, builder.ConnectionString);
        try
        {
            // Cada elemento es un lote aparte (CREATE TRIGGER debe ir solo en su lote).
            foreach (var batch in setup.Length == 0 ? [DefaultSetup] : setup)
                await ExecuteAsync(source.ConnectionString, batch);
            return source;
        }
        catch
        {
            await source.DisposeAsync();
            throw;
        }
    }

    public async Task<long> CountAsync(string table)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand($"SELECT COUNT_BIG(*) FROM {table};", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    public async Task<bool> DatabaseExistsAsync(string name)
    {
        await using var connection = new SqlConnection(_master);
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT DB_ID(@name);", connection);
        command.Parameters.AddWithValue("@name", name);
        return await command.ExecuteScalarAsync() is not DBNull;
    }

    public async Task<bool> FileExistsAsync(string path)
    {
        await using var connection = new SqlConnection(_master);
        await connection.OpenAsync();
        await using var command = new SqlCommand("SELECT file_exists FROM sys.dm_os_file_exists(@path);", connection);
        command.Parameters.AddWithValue("@path", path);
        return Convert.ToBoolean(await command.ExecuteScalarAsync());
    }

    public async Task<List<string>> DatabaseFilesAsync(string database)
    {
        await using var connection = new SqlConnection(_master);
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            "SELECT physical_name FROM sys.master_files WHERE database_id = DB_ID(@name);", connection);
        command.Parameters.AddWithValue("@name", database);
        await using var reader = await command.ExecuteReaderAsync();
        var files = new List<string>();
        while (await reader.ReadAsync())
            files.Add(reader.GetString(0));
        return files;
    }

    public Task ExecuteOnMasterAsync(string sql) => ExecuteAsync(_master, sql);

    public async ValueTask DisposeAsync()
    {
        SqlConnection.ClearAllPools();
        await ExecuteAsync(_master,
            $"ALTER DATABASE [{Name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{Name}];");
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
