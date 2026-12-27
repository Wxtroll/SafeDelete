using SafeDelete.Cli;
using SafeDelete.Core;

namespace SafeDelete.Tests;

/// <summary>Simulación completa, de la CLI a SQL Server, sobre una base desechable.</summary>
public class DeleteSimulatorTests
{
    // Medicos <- Citas (CASCADE) <- Notas (CASCADE)
    // Medicos <- Pagos (NO ACTION): solo el médico 2 tiene pagos.
    private const string Schema = """
        CREATE TABLE Medicos (MedicoId int PRIMARY KEY);
        CREATE TABLE Citas (CitaId int PRIMARY KEY,
            MedicoId int NOT NULL CONSTRAINT FK_Citas_Medicos REFERENCES Medicos ON DELETE CASCADE);
        CREATE TABLE Notas (NotaId int PRIMARY KEY,
            CitaId int NOT NULL CONSTRAINT FK_Notas_Citas REFERENCES Citas ON DELETE CASCADE);
        CREATE TABLE Pagos (PagoId int PRIMARY KEY,
            MedicoId int NOT NULL CONSTRAINT FK_Pagos_Medicos REFERENCES Medicos);
        INSERT Medicos VALUES (1), (2), (3);
        INSERT Citas VALUES (10, 1), (11, 1), (12, 2), (13, 3);
        INSERT Notas VALUES (100, 10), (101, 10), (102, 11), (103, 13);
        INSERT Pagos VALUES (1000, 2), (1001, 2);
        """;

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(TemporarySource source, string sql)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exitCode = await App.RunAsync([sql], source.ConnectionString, output, error);

        // Seguridad: pase lo que pase, la copia que se creó ya no debe existir.
        var copy = System.Text.RegularExpressions.Regex.Match(output.ToString(), @"Copia: (SafeDelete_\w+)");
        if (copy.Success)
            Assert.False(await source.DatabaseExistsAsync(copy.Groups[1].Value), $"Quedó la copia {copy.Groups[1].Value}");

        return (exitCode, output.ToString(), error.ToString());
    }

    [SqlServerFact]
    public async Task Cuenta_las_filas_borradas_en_cascada()
    {
        await using var source = await TemporarySource.CreateAsync(Schema);
        await using var copy = await DatabaseCopy.CreateAsync(source.ConnectionString);
        var sql = "DELETE FROM Medicos WHERE MedicoId = 1";
        var validation = DeleteValidator.Validate(sql);
        var foreignKeys = await DatabaseReader.ListForeignKeysAsync(copy.ConnectionString);

        var result = await DeleteSimulator.RunAsync(copy, sql, validation, validation.Target!, foreignKeys);

        Assert.Null(result.Blocked);
        var deleted = result.Counts.ToDictionary(c => c.Table.Name, c => c.Deleted);
        Assert.Equal(1, deleted["Medicos"]);
        Assert.Equal(2, deleted["Citas"]);
        Assert.Equal(3, deleted["Notas"]);
        Assert.Equal(0, deleted["Pagos"]);
    }

    [SqlServerFact]
    public async Task La_simulacion_deshace_todo_en_la_copia()
    {
        await using var source = await TemporarySource.CreateAsync(Schema);
        await using var copy = await DatabaseCopy.CreateAsync(source.ConnectionString);
        var sql = "DELETE FROM Medicos WHERE MedicoId = 1";
        var validation = DeleteValidator.Validate(sql);
        var foreignKeys = await DatabaseReader.ListForeignKeysAsync(copy.ConnectionString);

        await DeleteSimulator.RunAsync(copy, sql, validation, validation.Target!, foreignKeys);
        var again = await DeleteSimulator.RunAsync(copy, sql, validation, validation.Target!, foreignKeys);

        // Si el primer DELETE no se hubiera deshecho, el segundo no encontraría filas.
        Assert.Equal(3, again.Counts.First(c => c.Table.Name == "Medicos").Before);
    }

    [SqlServerFact]
    public async Task Una_relacion_no_action_bloquea_y_cuenta_las_filas_hijas()
    {
        await using var source = await TemporarySource.CreateAsync(Schema);

        var (exitCode, output, _) = await RunAsync(source, "DELETE FROM Medicos WHERE MedicoId = 2 OR MedicoId = 3");

        Assert.Equal(App.ExitBlocked, exitCode);
        Assert.Contains("FK_Pagos_Medicos", output);
        Assert.Contains("Filas que lo impiden: 2 en dbo.Pagos", output);
    }

    [SqlServerFact]
    public async Task La_base_original_queda_intacta()
    {
        await using var source = await TemporarySource.CreateAsync(Schema);

        var (exitCode, output, error) = await RunAsync(source, "DELETE FROM Medicos WHERE MedicoId = 1");

        Assert.Equal(App.ExitOk, exitCode);
        Assert.Contains("Copia y respaldo eliminados.", output);
        Assert.Empty(error);
        Assert.Equal(3, await source.CountAsync("Medicos"));
        Assert.Equal(4, await source.CountAsync("Citas"));
        Assert.Equal(4, await source.CountAsync("Notas"));
    }

    [SqlServerFact]
    public async Task Avisa_de_los_triggers_de_las_tablas_afectadas()
    {
        await using var source = await TemporarySource.CreateAsync(Schema,
            "CREATE TABLE Bitacora (Texto nvarchar(100));",
            "CREATE TRIGGER TR_Citas_Borrado ON Citas AFTER DELETE AS INSERT Bitacora VALUES (N'borrado');");

        var (exitCode, output, _) = await RunAsync(source, "DELETE FROM Medicos WHERE MedicoId = 1");

        Assert.Equal(App.ExitOk, exitCode);
        Assert.Contains("AVISO: dbo.Citas tiene el trigger TR_Citas_Borrado", output);
        Assert.Equal(0, await source.CountAsync("Bitacora"));
    }

    [SqlServerFact]
    public async Task Un_trigger_que_menciona_otra_base_aborta()
    {
        await using var source = await TemporarySource.CreateAsync(Schema,
            "CREATE TRIGGER TR_Citas_Fuera ON Citas AFTER DELETE AS INSERT OtraBase.dbo.Bitacora VALUES (N'borrado');");

        var (exitCode, output, error) = await RunAsync(source, "DELETE FROM Medicos WHERE MedicoId = 1");

        Assert.Equal(App.ExitError, exitCode);
        Assert.Contains("TR_Citas_Fuera", error);
        Assert.Contains("Se aborta", error);
        Assert.DoesNotContain("Borradas", output);
        Assert.Contains("Copia y respaldo eliminados.", output);
    }

    [SqlServerFact]
    public async Task Una_columna_que_no_existe_da_un_mensaje_claro_y_en_orden()
    {
        await using var source = await TemporarySource.CreateAsync(Schema);
        // Un solo escritor para las dos salidas, para ver el orden real de los mensajes.
        var all = new StringWriter();

        var exitCode = await App.RunAsync(["DELETE FROM Medicos WHERE Nada = 1"], source.ConnectionString, all, all);

        var text = all.ToString();
        Assert.Equal(App.ExitError, exitCode);
        Assert.Contains("la columna Nada no existe", text);
        Assert.True(text.IndexOf("la columna Nada") < text.IndexOf("Copia y respaldo eliminados."),
            "El error debe salir antes del aviso de limpieza.");
        var copy = System.Text.RegularExpressions.Regex.Match(text, @"Copia: (SafeDelete_\w+)").Groups[1].Value;
        Assert.False(await source.DatabaseExistsAsync(copy));
    }

    [SqlServerFact]
    public async Task Cancelar_al_empezar_la_copia_lo_dice_y_limpia()
    {
        await using var source = await TemporarySource.CreateAsync(Schema);
        using var cancellation = new CancellationTokenSource();
        // Cancela en cuanto la CLI anuncia la copia: el BACKUP arranca ya cancelado o se corta.
        var output = new CancelOnText("Creando copia", cancellation);
        var error = new StringWriter();

        var exitCode = await App.RunAsync(["DELETE FROM Medicos WHERE MedicoId = 1"], source.ConnectionString,
            output, error, cancellation.Token);

        Assert.Equal(App.ExitError, exitCode);
        Assert.Equal("Cancelado por el usuario.", error.ToString().Trim());
        Assert.Contains("Copia y respaldo eliminados.", output.ToString());
        Assert.Equal(3, await source.CountAsync("Medicos"));
    }

    /// <summary>Escritor que cancela cuando aparece un texto, como si el usuario presionara Ctrl+C.</summary>
    private sealed class CancelOnText(string text, CancellationTokenSource cancellation) : StringWriter
    {
        public override void WriteLine(string? value)
        {
            base.WriteLine(value);
            if (value?.Contains(text) == true)
                cancellation.Cancel();
        }
    }

    [SqlServerFact]
    public async Task Set_null_cuenta_filas_modificadas_y_no_borradas()
    {
        // Citas.ConsultorioId pasa a NULL al borrar el consultorio. Una cita ya tenía NULL de antes.
        await using var source = await TemporarySource.CreateAsync("""
            CREATE TABLE Consultorios (ConsultorioId int PRIMARY KEY);
            CREATE TABLE Citas (CitaId int PRIMARY KEY,
                ConsultorioId int NULL CONSTRAINT FK_Citas_Consultorios REFERENCES Consultorios ON DELETE SET NULL);
            INSERT Consultorios VALUES (1), (2);
            INSERT Citas VALUES (10, 1), (11, 1), (12, 2), (13, NULL);
            """);

        var (exitCode, output, _) = await RunAsync(source, "DELETE FROM Consultorios WHERE ConsultorioId = 1");

        Assert.Equal(App.ExitOk, exitCode);
        var citas = output.Split('\n').Single(l => l.StartsWith("dbo.Citas"));
        // Antes 4, después 4, borradas 0, modificadas 2.
        Assert.Equal(["dbo.Citas", "4", "4", "0", "2"], citas.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("Filas borradas: 1. Filas modificadas por SET NULL: 2.", output);
    }

    [SqlServerFact]
    public async Task Un_delete_sin_dependencias_solo_cuenta_su_tabla()
    {
        await using var source = await TemporarySource.CreateAsync(Schema);

        var (exitCode, output, error) = await RunAsync(source, "DELETE FROM Notas WHERE CitaId = 10");

        Assert.Equal(App.ExitOk, exitCode);
        Assert.Empty(error);
        Assert.Contains("Filas borradas: 2. Filas modificadas por SET NULL: 0.", output);
        Assert.DoesNotContain("dbo.Citas", output);
        Assert.Equal(4, await source.CountAsync("Notas"));
    }
}
