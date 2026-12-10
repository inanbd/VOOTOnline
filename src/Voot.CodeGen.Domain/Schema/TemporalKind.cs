namespace Voot.CodeGen.Domain.Schema;

/// <summary>
/// A table's part in system versioning. The values match the catalog's
/// <c>sys.tables.temporal_type</c>.
/// </summary>
public enum TemporalKind
{
    None = 0,

    /// <summary>The history table of a system-versioned table.</summary>
    History = 1,

    /// <summary>A system-versioned temporal table.</summary>
    SystemVersioned = 2
}
