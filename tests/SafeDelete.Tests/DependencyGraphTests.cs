using SafeDelete.Core;

namespace SafeDelete.Tests;

public class DependencyGraphTests
{
    private static TableInfo T(string name) => new("dbo", name);

    // Una FK: la tabla hija apunta a la tabla padre.
    private static ForeignKeyInfo Fk(string child, string parent, string column = "Id") =>
        new($"FK_{child}_{parent}_{column}", T(child), column, T(parent), "Id", DeleteAction.NoAction, IsDisabled: false);

    [Fact]
    public void Sin_dependientes_devuelve_solo_la_tabla()
    {
        var result = DependencyGraph.FindAffectedTables(T("Medicos"), []);

        Assert.Equal([T("Medicos")], result);
    }

    [Fact]
    public void La_tabla_raiz_va_primero()
    {
        var result = DependencyGraph.FindAffectedTables(T("Medicos"), [Fk("Citas", "Medicos")]);

        Assert.Equal(T("Medicos"), result[0]);
    }

    [Fact]
    public void Sigue_la_cadena_completa_de_dependencias()
    {
        // Medicos <- Citas <- Consultas <- Recetas, como en CitasMedicas.
        var foreignKeys = new[]
        {
            Fk("Citas", "Medicos"),
            Fk("Consultas", "Citas"),
            Fk("Recetas", "Consultas"),
            Fk("Medicos", "Especialidades"), // apunta hacia arriba: no debe aparecer
        };

        var result = DependencyGraph.FindAffectedTables(T("Medicos"), foreignKeys);

        Assert.Equal(4, result.Count);
        Assert.Equivalent(new[] { T("Medicos"), T("Citas"), T("Consultas"), T("Recetas") }, result);
        Assert.DoesNotContain(T("Especialidades"), result);
    }

    [Fact]
    public void Incluye_todos_los_hijos_de_una_tabla()
    {
        var foreignKeys = new[] { Fk("Citas", "Pacientes"), Fk("Facturas", "Pacientes"), Fk("Alergias", "Pacientes") };

        var result = DependencyGraph.FindAffectedTables(T("Pacientes"), foreignKeys);

        Assert.Equivalent(new[] { T("Pacientes"), T("Citas"), T("Facturas"), T("Alergias") }, result);
    }

    [Fact]
    public void Una_tabla_que_apunta_a_si_misma_no_se_repite()
    {
        // Empleados.JefeId -> Empleados.Id
        var result = DependencyGraph.FindAffectedTables(T("Empleados"), [Fk("Empleados", "Empleados", "JefeId")]);

        Assert.Equal([T("Empleados")], result);
    }

    [Fact]
    public void Un_ciclo_termina_y_no_repite_tablas()
    {
        // A -> B y B -> A
        var foreignKeys = new[] { Fk("B", "A"), Fk("A", "B"), Fk("C", "B") };

        var result = DependencyGraph.FindAffectedTables(T("A"), foreignKeys);

        Assert.Equal(3, result.Count);
        Assert.Equivalent(new[] { T("A"), T("B"), T("C") }, result);
    }

    [Fact]
    public void Una_fk_de_dos_columnas_no_duplica_la_tabla()
    {
        // La misma FK aparece dos veces, una por columna.
        var foreignKeys = new[] { Fk("Detalle", "Pedidos", "PedidoId"), Fk("Detalle", "Pedidos", "Linea") };

        var result = DependencyGraph.FindAffectedTables(T("Pedidos"), foreignKeys);

        Assert.Equal([T("Pedidos"), T("Detalle")], result);
    }

    [Fact]
    public void Dos_caminos_hacia_la_misma_tabla_no_la_duplican()
    {
        // A <- B <- D  y  A <- C <- D
        var foreignKeys = new[] { Fk("B", "A"), Fk("C", "A"), Fk("D", "B"), Fk("D", "C") };

        var result = DependencyGraph.FindAffectedTables(T("A"), foreignKeys);

        Assert.Equal(4, result.Count);
        Assert.Single(result, t => t == T("D"));
    }
}
