using SafeDelete.Cli;

namespace SafeDelete.Tests;

public class AppTests
{
    private const string ValidDelete = "DELETE FROM Medicos WHERE MedicoId = 3";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Sin_cadena_de_conexion_devuelve_error_y_explica_que_falta(string? connectionString)
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var exitCode = await App.RunAsync([ValidDelete], connectionString, output, error);

        Assert.Equal(App.ExitError, exitCode);
        Assert.Contains(App.ConnectionVariable, error.ToString());
        Assert.Empty(output.ToString());
    }

    [Fact]
    public async Task Cadena_con_formato_invalido_devuelve_error()
    {
        var error = new StringWriter();

        var exitCode = await App.RunAsync([ValidDelete], "esto no es una cadena de conexión", new StringWriter(), error);

        Assert.Equal(App.ExitError, exitCode);
        Assert.Contains("no es válida", error.ToString());
    }

    [Fact]
    public async Task Sin_argumento_muestra_como_se_usa()
    {
        var error = new StringWriter();

        var exitCode = await App.RunAsync([], "Server=x", new StringWriter(), error);

        Assert.Equal(App.ExitError, exitCode);
        Assert.Contains("Uso:", error.ToString());
    }

    [Fact]
    public async Task Rechaza_la_instruccion_antes_de_conectarse()
    {
        var error = new StringWriter();

        // Sin cadena de conexión: si llegara a conectarse, el error sería otro.
        var exitCode = await App.RunAsync(["UPDATE Medicos SET Activo = 0"], null, new StringWriter(), error);

        Assert.Equal(App.ExitError, exitCode);
        Assert.Contains("rechazada", error.ToString());
    }
}
