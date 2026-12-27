namespace SafeDelete.Core;

/// <summary>Una tabla de la base, identificada por su esquema y su nombre.</summary>
public sealed record TableInfo(string Schema, string Name)
{
    public override string ToString() => $"{Schema}.{Name}";
}
