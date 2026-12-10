namespace Voot.CodeGen.Domain.Schema;

/// <summary>A <c>CHECK</c> constraint declared on a table.</summary>
public sealed class CheckConstraintModel
{
    public required string Name { get; init; }

    /// <summary>
    /// The expression as the catalog stores it, parentheses included, e.g. <c>([Qty]&gt;(0))</c>.
    /// Null when the login may not see definitions (it lacks <c>VIEW DEFINITION</c>).
    /// </summary>
    public required string? Definition { get; init; }

    public bool NotForReplication { get; init; }

    /// <summary>True when the constraint exists but is not enforced (<c>NOCHECK</c>).</summary>
    public bool IsDisabled { get; init; }
}
