using Microsoft.Data.SqlClient;
using SafeDelete.Core;

namespace SafeDelete.Tests;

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
}
