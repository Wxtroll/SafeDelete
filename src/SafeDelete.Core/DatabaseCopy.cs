using System.Data;
using Microsoft.Data.SqlClient;

namespace SafeDelete.Core;

/// <summary>
/// Copia temporal de una base, creada con BACKUP y RESTORE.
/// Se usa con "await using" para que se borre al terminar, aunque haya un error.
/// </summary>
public sealed class DatabaseCopy : IAsyncDisposable
{
    public const string Prefix = "SafeDelete_";

    // Respaldos y restauraciones pueden tardar más que el tiempo de espera normal (30 s).
    private const int LongTimeoutSeconds = 600;

    private readonly string _masterConnectionString;
    private bool _backupAttempted;
    private bool _restoreAttempted;
    private bool _disposed;
    private readonly List<string> _cleanupProblems = [];
    private readonly List<string> _restoredFiles = [];

    public string SourceDatabase { get; }
    public string Name { get; }
    public string ConnectionString { get; }
    public string BackupFile { get; private set; } = "";

    /// <summary>Lo que no se pudo limpiar. Vacía si todo se borró bien.</summary>
    public IReadOnlyList<string> CleanupProblems => _cleanupProblems;

    private DatabaseCopy(string sourceDatabase, string name, string masterConnectionString, string copyConnectionString)
    {
        SourceDatabase = sourceDatabase;
        Name = name;
        _masterConnectionString = masterConnectionString;
        ConnectionString = copyConnectionString;
    }

    /// <summary>
    /// Prepara la copia (nombre y conexiones) sin tocar el servidor.
    /// Quien la usa debe llamar a DisposeAsync aunque CopyAsync falle a la mitad.
    /// </summary>
    public static DatabaseCopy Prepare(string connectionString)
    {
        var builder = new SqlConnectionStringBuilder(connectionString);
        var source = builder.InitialCatalog;
        if (string.IsNullOrWhiteSpace(source))
            throw new InvalidOperationException("La cadena de conexión debe indicar la base con Database=...");

        var name = Prefix + Guid.NewGuid().ToString("N");

        // Las operaciones de respaldo se hacen conectados a master, no a la base original.
        builder.InitialCatalog = "master";
        var master = builder.ConnectionString;
        builder.InitialCatalog = name;
        return new DatabaseCopy(source, name, master, builder.ConnectionString);
    }

    /// <summary>Hace el BACKUP y el RESTORE de la copia preparada.</summary>
    public Task CopyAsync(CancellationToken cancellationToken = default) => BackupAndRestoreAsync(cancellationToken);

    /// <summary>Prepara y crea la copia. Si falla a la mitad, limpia lo que alcanzó a crearse.</summary>
    public static async Task<DatabaseCopy> CreateAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        var copy = Prepare(connectionString);
        try
        {
            await copy.CopyAsync(cancellationToken);
            return copy;
        }
        catch
        {
            await copy.DisposeAsync();
            throw;
        }
    }

    /// <summary>Abre una conexión a la copia y comprueba con DB_NAME() que de verdad está en ella.</summary>
    public async Task<SqlConnection> OpenVerifiedConnectionAsync(CancellationToken cancellationToken = default)
    {
        var connection = new SqlConnection(ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken);
            await using var command = new SqlCommand("SELECT DB_NAME();", connection);
            var current = (string?)await command.ExecuteScalarAsync(cancellationToken);
            if (current != Name)
                throw new InvalidOperationException($"La conexión está en '{current}' y no en la copia '{Name}'. Se aborta.");
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private async Task BackupAndRestoreAsync(CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_masterConnectionString);
        await connection.OpenAsync(cancellationToken);

        var backupFolder = await ScalarAsync(connection, "SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(4000));", cancellationToken);
        var dataFolder = await ScalarAsync(connection, "SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(4000));", cancellationToken);
        var logFolder = await ScalarAsync(connection, "SELECT CAST(SERVERPROPERTY('InstanceDefaultLogPath') AS nvarchar(4000));", cancellationToken);
        BackupFile = Combine(backupFolder, Name + ".bak");

        // 1. Respaldo de la base original. Es lo único que se ejecuta sobre ella además de leer.
        //    COPY_ONLY: no altera la cadena de respaldos normales de la base.
        _backupAttempted = true;
        await ExecuteAsync(connection,
            "BACKUP DATABASE @source TO DISK = @file WITH COPY_ONLY, INIT, CHECKSUM;",
            cancellationToken, ("@source", SourceDatabase), ("@file", BackupFile));

        // 2. Los archivos que contiene el respaldo (datos y log), para darles nombres nuevos.
        var files = new List<(string LogicalName, string Type)>();
        await using (var command = new SqlCommand("RESTORE FILELISTONLY FROM DISK = @file;", connection))
        {
            command.Parameters.Add("@file", SqlDbType.NVarChar, 4000).Value = BackupFile;
            command.CommandTimeout = LongTimeoutSeconds;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
                files.Add((reader.GetString(reader.GetOrdinal("LogicalName")), reader.GetString(reader.GetOrdinal("Type"))));
        }

        // 3. Nunca restaurar sobre una base que ya exista.
        var exists = await ScalarAsync(connection, "SELECT CAST(DB_ID(@name) AS nvarchar(20));", cancellationToken, ("@name", Name));
        if (exists != "")
            throw new InvalidOperationException($"Ya existe una base llamada {Name}. Se aborta.");

        // 4. RESTORE con MOVE: cada archivo va a un nombre nuevo para no pisar los de la base original.
        var moves = new List<string>();
        var parameters = new List<(string, string)> { ("@name", Name), ("@file", BackupFile) };
        for (int i = 0; i < files.Count; i++)
        {
            var (logicalName, type) = files[i];
            var folder = type == "L" ? logFolder : dataFolder;
            var extension = type == "L" ? ".ldf" : i == 0 ? ".mdf" : ".ndf";
            moves.Add($"MOVE @logical{i} TO @physical{i}");
            parameters.Add(($"@logical{i}", logicalName));
            var physical = Combine(folder, $"{Name}_{i}{extension}");
            parameters.Add(($"@physical{i}", physical));
            _restoredFiles.Add(physical);
        }

        _restoreAttempted = true;
        await ExecuteAsync(connection,
            $"RESTORE DATABASE @name FROM DISK = @file WITH {string.Join(", ", moves)}, RECOVERY;",
            cancellationToken, parameters.ToArray());
    }

    /// <summary>Borra la copia y el respaldo. Nunca lanza excepciones: anota los problemas en CleanupProblems.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        // La limpieza no usa el token de cancelación: debe correr aunque el usuario haya cancelado.
        try
        {
            await using var connection = new SqlConnection(_masterConnectionString);
            await connection.OpenAsync();

            if (_restoreAttempted)
            {
                await TryAsync("borrar la copia", () => DropCopyAsync(connection));
                await TryAsync("borrar los archivos de la restauración", () => DeleteOrphanFilesAsync(connection));
            }
            if (_backupAttempted)
                await TryAsync("borrar el respaldo", () => ExecuteAsync(connection,
                    "EXEC master.sys.xp_delete_files @file;", CancellationToken.None, ("@file", BackupFile)));
        }
        catch (Exception ex)
        {
            _cleanupProblems.Add($"No se pudo conectar para limpiar: {ex.Message}");
        }
    }

    private async Task DropCopyAsync(SqlConnection connection)
    {
        // Doble seguro: solo se borra una base con el prefijo y con el nombre que creó esta ejecución.
        if (!Name.StartsWith(Prefix, StringComparison.Ordinal))
            throw new InvalidOperationException($"Nombre inesperado: {Name}. No se borra.");

        // Cierra las conexiones que el pool de .NET mantiene abiertas hacia la copia.
        SqlConnection.ClearPool(new SqlConnection(ConnectionString));

        // QUOTENAME pone el nombre entre corchetes de forma segura.
        // Si la restauración quedó a medias, la base no está ONLINE y no admite SINGLE_USER.
        await ExecuteAsync(connection, """
            IF DB_ID(@name) IS NOT NULL
            BEGIN
                DECLARE @sql nvarchar(max) = N'';
                IF DATABASEPROPERTYEX(@name, 'Status') = 'ONLINE'
                    SET @sql = N'ALTER DATABASE ' + QUOTENAME(@name) + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE; ';
                SET @sql += N'DROP DATABASE ' + QUOTENAME(@name) + N';';
                EXEC sys.sp_executesql @sql;
            END
            """, CancellationToken.None, ("@name", Name));
    }

    /// <summary>
    /// Si el RESTORE se cancela a mitad, SQL Server puede dejar los .mdf/.ldf creados sin registrar la base.
    /// DROP DATABASE no los borra porque la base no existe: hay que borrarlos uno por uno.
    /// </summary>
    private async Task DeleteOrphanFilesAsync(SqlConnection connection)
    {
        // Si la base sigue existiendo (el DROP falló), los archivos son suyos: no se tocan.
        if (await ScalarAsync(connection, "SELECT CAST(DB_ID(@name) AS nvarchar(20));", CancellationToken.None, ("@name", Name)) != "")
            return;

        foreach (var file in _restoredFiles)
        {
            // Doble seguro: solo archivos con el nombre único de esta ejecución.
            if (!file.Contains(Name, StringComparison.Ordinal))
                throw new InvalidOperationException($"Archivo inesperado: {file}. No se borra.");

            if (await FileExistsAsync(connection, file))
                await ExecuteAsync(connection, "EXEC master.sys.xp_delete_files @file;", CancellationToken.None, ("@file", file));
            if (await FileExistsAsync(connection, file))
                _cleanupProblems.Add($"Quedó el archivo {file} en el servidor.");
        }
    }

    private static async Task<bool> FileExistsAsync(SqlConnection connection, string path) =>
        await ScalarAsync(connection, "SELECT CAST(file_exists AS nvarchar(1)) FROM sys.dm_os_file_exists(@file);",
            CancellationToken.None, ("@file", path)) == "1";

    private async Task TryAsync(string what, Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { _cleanupProblems.Add($"No se pudo {what}: {ex.Message}"); }
    }

    private static async Task ExecuteAsync(SqlConnection connection, string sql, CancellationToken cancellationToken,
        params (string Name, string Value)[] parameters)
    {
        await using var command = new SqlCommand(sql, connection) { CommandTimeout = LongTimeoutSeconds };
        foreach (var (name, value) in parameters)
            command.Parameters.Add(name, SqlDbType.NVarChar, 4000).Value = value;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<string> ScalarAsync(SqlConnection connection, string sql, CancellationToken cancellationToken,
        params (string Name, string Value)[] parameters)
    {
        await using var command = new SqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
            command.Parameters.Add(name, SqlDbType.NVarChar, 4000).Value = value;
        return await command.ExecuteScalarAsync(cancellationToken) as string ?? "";
    }

    // El servidor puede ser Linux (/) o Windows (\), sin importar dónde corra SafeDelete.
    private static string Combine(string folder, string file)
    {
        var separator = folder.Contains('\\') ? '\\' : '/';
        return folder.TrimEnd('/', '\\') + separator + file;
    }
}
