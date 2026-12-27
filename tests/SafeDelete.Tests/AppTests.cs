using SafeDelete.Cli;

namespace SafeDelete.Tests;

public class AppTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Sin_cadena_de_conexion_devuelve_error_y_explica_que_falta(string? connectionString)
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var exitCode = await App.RunAsync(connectionString, output, error);

        Assert.Equal(App.ExitError, exitCode);
        Assert.Contains(App.ConnectionVariable, error.ToString());
        Assert.Empty(output.ToString());
    }

    [Fact]
    public async Task Cadena_con_formato_invalido_devuelve_error()
    {
        var error = new StringWriter();

        var exitCode = await App.RunAsync("esto no es una cadena de conexión", new StringWriter(), error);

        Assert.Equal(App.ExitError, exitCode);
        Assert.Contains("no es válida", error.ToString());
    }
}
