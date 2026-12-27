using Microsoft.Data.SqlClient;
using SafeDelete.Cli;

namespace SafeDelete.Tests;

/// <summary>Errores de conexión: deben verse claros y en español, sin perder el detalle original.</summary>
public class ErrorMessageTests
{
    private const string ValidDelete = "DELETE FROM Medicos WHERE MedicoId = 1";

    private static async Task<(int ExitCode, string Error)> RunAsync(string connectionString)
    {
        var error = new StringWriter();
        var exitCode = await App.RunAsync([ValidDelete], connectionString, new StringWriter(), error);
        return (exitCode, error.ToString());
    }

    [Fact]
    public async Task Servidor_apagado_explica_que_no_se_pudo_conectar()
    {
        // Puerto 1 local: nadie escucha ahí, la conexión se rechaza al instante.
        var (exitCode, error) = await RunAsync(
            "Server=127.0.0.1,1;Database=X;User Id=a;Password=b;Connect Timeout=3;TrustServerCertificate=True");

        Assert.Equal(App.ExitError, exitCode);
        Assert.Contains("no se pudo conectar al servidor", error);
        Assert.Contains("(SQL Server", error); // el detalle original no se oculta
    }

    [SqlServerFact]
    public async Task Contrasena_incorrecta_lo_dice_claramente()
    {
        var builder = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(SqlServerFactAttribute.Variable))
        {
            Password = "contraseña-equivocada"
        };

        var (exitCode, error) = await RunAsync(builder.ConnectionString);

        Assert.Equal(App.ExitError, exitCode);
        Assert.Contains("usuario o contraseña incorrectos", error);
    }

    [SqlServerFact]
    public async Task Base_que_no_existe_lo_dice_claramente()
    {
        var builder = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable(SqlServerFactAttribute.Variable))
        {
            InitialCatalog = $"NoExiste_{Guid.NewGuid():N}"
        };

        var (exitCode, error) = await RunAsync(builder.ConnectionString);

        Assert.Equal(App.ExitError, exitCode);
        Assert.Contains("la base indicada en la cadena de conexión no existe", error);
    }
}
