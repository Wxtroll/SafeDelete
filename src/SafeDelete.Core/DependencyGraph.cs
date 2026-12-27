namespace SafeDelete.Core;

/// <summary>Recorre las relaciones para saber qué tablas puede afectar un DELETE.</summary>
public static class DependencyGraph
{
    /// <summary>
    /// Devuelve root primero y después todas las tablas que dependen de ella,
    /// directa o indirectamente, sin repetir. Debe terminar aunque haya ciclos.
    /// </summary>
    public static IReadOnlyList<TableInfo> FindAffectedTables(TableInfo root, IReadOnlyList<ForeignKeyInfo> foreignKeys)
    {
        // [YO] Día 4: recorrido de tablas dependientes, cuidando los ciclos.
        var resultado = new List<TableInfo>();
        resultado.Add(root);
        
        var visitadas = new HashSet<TableInfo>();
        visitadas.Add(root);
        
        var pendientes = new Queue<TableInfo>();
        pendientes.Enqueue(root);
        
        while (pendientes.Count > 0)
        {
            var actual = pendientes.Dequeue();
        
            foreach (var fk in foreignKeys)
            {
                if (fk.Parent == actual && visitadas.Add(fk.Child))
                {
                    resultado.Add(fk.Child);
                    pendientes.Enqueue(fk.Child);
                }
            }
        }
        
        return resultado;
    }
}
