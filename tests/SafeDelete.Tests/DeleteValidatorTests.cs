using SafeDelete.Core;

namespace SafeDelete.Tests;

public class DeleteValidatorTests
{
    [Fact]
    public void Acepta_un_delete_simple_y_devuelve_la_tabla()
    {
        var result = DeleteValidator.Validate("DELETE FROM Medicos WHERE MedicoId = 3");

        Assert.True(result.IsValid);
        Assert.Equal(new TableInfo("dbo", "Medicos"), result.Target);
        Assert.True(result.HasWhere);
    }

    [Fact]
    public void Respeta_el_esquema_escrito()
    {
        var result = DeleteValidator.Validate("DELETE FROM ventas.Pedidos WHERE Id = 1");

        Assert.Equal(new TableInfo("ventas", "Pedidos"), result.Target);
    }

    [Fact]
    public void Acepta_subconsultas_dentro_de_la_misma_base()
    {
        var result = DeleteValidator.Validate(
            "DELETE FROM Citas WHERE MedicoId IN (SELECT MedicoId FROM dbo.Medicos WHERE Activo = 0)");

        Assert.True(result.IsValid);
    }

    [Fact]
    public void Avisa_cuando_no_hay_where()
    {
        var result = DeleteValidator.Validate("DELETE FROM Medicos");

        Assert.True(result.IsValid);
        Assert.False(result.HasWhere);
    }

    [Theory]
    [InlineData("UPDATE Medicos SET Activo = 0", "Solo se permite DELETE")]
    [InlineData("DROP TABLE Medicos", "Solo se permite DELETE")]
    [InlineData("DELETE FROM Medicos WHERE MedicoId = 3; DROP TABLE Citas", "una sola instrucción")]
    [InlineData("DELETE FROM Medicos WHERE MedicoId = 3\nGO\nDELETE FROM Citas", "una sola instrucción")]
    [InlineData("DELETE FROM OtraBase.dbo.Medicos WHERE MedicoId = 3", "base o servidor")]
    [InlineData("DELETE FROM Servidor.OtraBase.dbo.Medicos", "base o servidor")]
    [InlineData("DELETE FROM Citas WHERE MedicoId IN (SELECT MedicoId FROM OtraBase.dbo.Medicos)", "base o servidor")]
    [InlineData("DELETE FROM Citas OUTPUT deleted.* INTO OtraBase.dbo.Copia WHERE CitaId = 1", "base o servidor")]
    [InlineData("DELETE FROM Citas WHERE CitaId = OtraBase.dbo.Siguiente()", "otra base")]
    [InlineData("DELETE FROM Citas WHERE CitaId IN (SELECT Id FROM OPENQUERY(Srv, 'SELECT 1 AS Id'))", "OPENQUERY")]
    [InlineData("DELETE c FROM Citas c JOIN Medicos m ON m.MedicoId = c.MedicoId", "FROM o JOIN")]
    [InlineData("WITH x AS (SELECT * FROM Citas) DELETE FROM x", "WITH")]
    [InlineData("DELETE FROM WHERE", "sintaxis")]
    [InlineData("", "vacía")]
    public void Rechaza_entradas_no_permitidas(string sql, string expectedMessage)
    {
        var result = DeleteValidator.Validate(sql);

        Assert.False(result.IsValid);
        Assert.Contains(expectedMessage, result.Error);
    }
}
