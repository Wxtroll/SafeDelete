namespace SafeDelete.Core;

/// <summary>Qué hace SQL Server con las filas hijas cuando se borra la fila padre.</summary>
public enum DeleteAction
{
    NoAction,   // Bloquea el DELETE si hay filas hijas.
    Cascade,    // Borra también las filas hijas.
    SetNull,    // Pone NULL en la columna de las filas hijas.
    SetDefault  // Pone el valor por defecto en la columna de las filas hijas.
}

/// <summary>
/// Una columna de una clave foránea: la tabla hija apunta a la tabla padre.
/// Una clave de varias columnas produce varias filas con el mismo Name.
/// </summary>
public sealed record ForeignKeyInfo(
    string Name,
    TableInfo Child,
    string ChildColumn,
    TableInfo Parent,
    string ParentColumn,
    DeleteAction OnDelete,
    bool IsDisabled)
{
    /// <summary>Convierte el texto de sys.foreign_keys.delete_referential_action_desc.</summary>
    public static DeleteAction ParseDeleteAction(string description) => description switch
    {
        "NO_ACTION" => DeleteAction.NoAction,
        "CASCADE" => DeleteAction.Cascade,
        "SET_NULL" => DeleteAction.SetNull,
        "SET_DEFAULT" => DeleteAction.SetDefault,
        _ => throw new ArgumentException($"Acción al borrar desconocida: {description}", nameof(description))
    };

    public override string ToString() =>
        $"{Child}.{ChildColumn} -> {Parent}.{ParentColumn} ({OnDelete})" + (IsDisabled ? " [DESHABILITADA]" : "");
}
