namespace Voot.CodeGen.Domain.Schema;

/// <summary>A <c>CHECK</c> constraint declared on a table.</summary>
public sealed class CheckConstraintModel
{
    public required string Name { get; init; }

    /// <summary>The expression as the catalog stores it, parentheses included, e.g. <c>([Qty]&gt;(0))</c>.</summary>
    public required string Definition { get; init; }
}
