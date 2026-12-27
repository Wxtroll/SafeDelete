using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace SafeDelete.Core;

/// <summary>Resultado de validar la instrucción que escribió el usuario.</summary>
public sealed record DeleteValidation(bool IsValid, string? Error, TableInfo? Target, bool HasWhere, string? WhereText = null)
// WhereText: la condición del WHERE sin la palabra WHERE, por ejemplo "MedicoId = 3".
{
    public static DeleteValidation Rejected(string error) => new(false, error, null, false);
}

/// <summary>
/// Revisa con el analizador oficial de T-SQL (ScriptDom) que la entrada sea
/// un solo DELETE y que no pueda salir de la copia de la base.
/// </summary>
public static class DeleteValidator
{
    public static DeleteValidation Validate(string? sql)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return DeleteValidation.Rejected("La instrucción está vacía.");

        // TSql160Parser entiende la sintaxis de SQL Server 2022.
        // initialQuotedIdentifiers: true trata "Nombre" como identificador, igual que SQL Server por defecto.
        var parser = new TSql160Parser(initialQuotedIdentifiers: true);
        var script = (TSqlScript)parser.Parse(new StringReader(sql), out IList<ParseError> errors);

        if (errors.Count > 0)
            return DeleteValidation.Rejected($"Error de sintaxis en la línea {errors[0].Line}: {errors[0].Message}");

        var statements = script.Batches.SelectMany(batch => batch.Statements).ToList();
        if (statements.Count != 1)
            return DeleteValidation.Rejected($"Se esperaba una sola instrucción y hay {statements.Count}.");

        if (statements[0] is not DeleteStatement delete)
            return DeleteValidation.Rejected(
                $"Solo se permite DELETE. Se recibió: {statements[0].GetType().Name.Replace("Statement", "").ToUpperInvariant()}.");

        // Revisa todo el árbol, incluidas las subconsultas del WHERE, buscando algo que apunte fuera de la base.
        var visitor = new ExternalReferenceVisitor();
        delete.Accept(visitor);
        if (visitor.Problems.Count > 0)
            return DeleteValidation.Rejected(visitor.Problems[0]);

        // Versión 1: solo la forma simple. Con FROM/JOIN o WITH, el destino puede ser un alias o una CTE.
        if (delete.WithCtesAndXmlNamespaces != null)
            return DeleteValidation.Rejected("No se admite WITH. Usa la forma: DELETE FROM Tabla WHERE ...");
        var specification = delete.DeleteSpecification;
        if (specification.FromClause != null)
            return DeleteValidation.Rejected("No se admite DELETE con FROM o JOIN. Usa la forma: DELETE FROM Tabla WHERE ...");
        if (specification.Target is not NamedTableReference target)
            return DeleteValidation.Rejected("El DELETE debe indicar una tabla por su nombre.");

        var name = target.SchemaObject;
        var table = new TableInfo(name.SchemaIdentifier?.Value ?? "dbo", name.BaseIdentifier.Value);

        var where = specification.WhereClause;
        return new DeleteValidation(true, null, table, HasWhere: where != null, WhereText: where?.SearchCondition == null ? null : Text(where.SearchCondition));
    }

    /// <summary>
    /// Revisa código T-SQL ajeno (por ejemplo, el de un trigger) y devuelve los motivos
    /// por los que podría salir de la base. Vacía si no encontró ninguno.
    /// </summary>
    public static IReadOnlyList<string> FindExternalReferences(string sql)
    {
        var parser = new TSql160Parser(initialQuotedIdentifiers: true);
        var fragment = parser.Parse(new StringReader(sql), out IList<ParseError> errors);
        if (errors.Count > 0)
            return [$"No se pudo analizar el código (línea {errors[0].Line}: {errors[0].Message})."];

        var visitor = new ExternalReferenceVisitor();
        fragment.Accept(visitor);
        return visitor.Problems;
    }

    /// <summary>Junta los motivos por los que la instrucción podría leer o escribir fuera de la copia.</summary>
    private sealed class ExternalReferenceVisitor : TSqlFragmentVisitor
    {
        public List<string> Problems { get; } = [];

        // Cualquier nombre de objeto: tablas, vistas, funciones de tabla, OUTPUT INTO...
        public override void Visit(SchemaObjectName node)
        {
            if (node.ServerIdentifier != null || node.DatabaseIdentifier != null)
                Problems.Add($"No se permiten nombres con base o servidor ({Text(node)}): saldrían de la copia.");
        }

        // Funciones escalares con base: OtraBase.dbo.Funcion()
        public override void Visit(FunctionCall node)
        {
            if (node.CallTarget is MultiPartIdentifierCallTarget target && target.MultiPartIdentifier.Count >= 2)
                Problems.Add($"No se permiten funciones de otra base ({Text(node)}): saldrían de la copia.");
        }

        public override void Visit(OpenRowsetTableReference node) => Problems.Add("No se permite OPENROWSET.");
        public override void Visit(BulkOpenRowset node) => Problems.Add("No se permite OPENROWSET.");
        public override void Visit(OpenQueryTableReference node) => Problems.Add("No se permite OPENQUERY.");
        public override void Visit(AdHocTableReference node) => Problems.Add("No se permite OPENDATASOURCE.");

        // SQL dinámico: el texto se arma al ejecutarse y no se puede revisar antes.
        public override void Visit(ExecutableStringList node) => Problems.Add("Usa SQL dinámico (EXEC con texto).");
        public override void Visit(ExecutableProcedureReference node)
        {
            var name = node.ProcedureReference?.ProcedureReference?.Name?.BaseIdentifier?.Value;
            if (string.Equals(name, "sp_executesql", StringComparison.OrdinalIgnoreCase))
                Problems.Add("Usa SQL dinámico (sp_executesql).");
        }

    }

    private static string Text(TSqlFragment node) =>
        string.Concat(Enumerable.Range(node.FirstTokenIndex, node.LastTokenIndex - node.FirstTokenIndex + 1)
            .Select(i => node.ScriptTokenStream[i].Text));
}
