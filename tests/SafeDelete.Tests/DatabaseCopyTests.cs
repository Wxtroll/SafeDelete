using Microsoft.Data.SqlClient;
using SafeDelete.Core;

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

public class DatabaseCopyTests
{
    [SqlServerFact]
    public async Task La_copia_y_el_respaldo_se_eliminan_aunque_ocurra_un_error()
    {
        await using var source = await TemporarySource.CreateAsync();
        string copyName = "", backupFile = "";

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await using var copy = await DatabaseCopy.CreateAsync(source.ConnectionString);
            copyName = copy.Name;
            backupFile = copy.BackupFile;
            Assert.True(await source.DatabaseExistsAsync(copyName));
            throw new InvalidOperationException("Error simulado a mitad de la simulación");
        });

        Assert.StartsWith(DatabaseCopy.Prefix, copyName);
        Assert.False(await source.DatabaseExistsAsync(copyName));
        Assert.False(await source.FileExistsAsync(backupFile));
    }

    [SqlServerFact]
    public async Task La_conexion_verificada_esta_en_la_copia_y_no_en_el_original()
    {
        await using var source = await TemporarySource.CreateAsync();
        await using var copy = await DatabaseCopy.CreateAsync(source.ConnectionString);
        await using var connection = await copy.OpenVerifiedConnectionAsync();

        await using var command = new SqlCommand("SELECT DB_NAME();", connection);
        Assert.Equal(copy.Name, await command.ExecuteScalarAsync());
        Assert.NotEqual(source.Name, copy.Name);
    }

    /// <summary>Base de origen desechable, para no depender de ninguna base real.</summary>
    private sealed class TemporarySource : IAsyncDisposable
    {
        private readonly string _master;
        public string Name { get; }
        public string ConnectionString { get; }

        private TemporarySource(string master, string name, string connectionString)
        {
            _master = master;
            Name = name;
            ConnectionString = connectionString;
        }

        public static async Task<TemporarySource> CreateAsync()
        {
            var builder = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(SqlServerFactAttribute.Variable))
            {
                InitialCatalog = "master"
            };
            var master = builder.ConnectionString;
            var name = $"SafeDeleteTestSrc_{Guid.NewGuid():N}";
            await ExecuteAsync(master, $"CREATE DATABASE [{name}];");
            builder.InitialCatalog = name;
            await ExecuteAsync(builder.ConnectionString, "CREATE TABLE Datos (Id int PRIMARY KEY); INSERT Datos VALUES (1), (2);");
            return new TemporarySource(master, name, builder.ConnectionString);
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
}
