using SafeDelete.Core;

namespace SafeDelete.Tests;

public class ForeignKeyInfoTests
{
    [Theory]
    [InlineData("NO_ACTION", DeleteAction.NoAction)]
    [InlineData("CASCADE", DeleteAction.Cascade)]
    [InlineData("SET_NULL", DeleteAction.SetNull)]
    [InlineData("SET_DEFAULT", DeleteAction.SetDefault)]
    public void Convierte_la_accion_al_borrar_de_sql_server(string description, DeleteAction expected)
    {
        Assert.Equal(expected, ForeignKeyInfo.ParseDeleteAction(description));
    }

    [Fact]
    public void Una_accion_desconocida_lanza_error()
    {
        Assert.Throws<ArgumentException>(() => ForeignKeyInfo.ParseDeleteAction("OTRA"));
    }

    [Fact]
    public void Marca_las_relaciones_deshabilitadas()
    {
        var foreignKey = new ForeignKeyInfo("FK_Citas_Medicos",
            new TableInfo("dbo", "Citas"), "MedicoId",
            new TableInfo("dbo", "Medicos"), "MedicoId",
            DeleteAction.NoAction, IsDisabled: true);

        Assert.Equal("dbo.Citas.MedicoId -> dbo.Medicos.MedicoId (NoAction) [DESHABILITADA]", foreignKey.ToString());
    }
}
