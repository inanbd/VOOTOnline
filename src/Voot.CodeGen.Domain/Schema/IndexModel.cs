namespace Voot.CodeGen.Domain.Schema;

/// <summary>A table index, used by the optional select/delete-by-index procedures.</summary>
public sealed class IndexModel
{
    public required string Name { get; init; }

    public required IReadOnlyList<ColumnModel> MemberColumns { get; init; }

    public bool IsUnique { get; init; }

    public bool IsPrimaryKey { get; init; }

    public bool IsClustered { get; init; }

    /// <summary>True when the index backs a <c>UNIQUE</c> constraint rather than being created on its own.</summary>
    public bool IsUniqueConstraint { get; init; }

    /// <summary>Non-key columns carried in the leaf level (<c>INCLUDE</c>), in their declared order.</summary>
    public IReadOnlyList<ColumnModel> IncludedColumns { get; init; } = [];

    /// <summary>Key columns sorted descending; every other key column is ascending.</summary>
    public IReadOnlyList<string> DescendingColumns { get; init; } = [];

    /// <summary>The <c>WHERE</c> predicate of a filtered index, as the catalog stores it.</summary>
    public string? FilterDefinition { get; init; }

    /// <summary>
    /// The catalog's index type, e.g. <c>CLUSTERED</c>, <c>NONCLUSTERED</c>, <c>XML</c> or
    /// <c>NONCLUSTERED COLUMNSTORE</c>; null when it was not read.
    /// </summary>
    public string? TypeDescription { get; init; }

    /// <summary>
    /// True when the index is filtered. Normally <see cref="FilterDefinition"/> then holds the
    /// predicate; it is null when the login may not see definitions.
    /// </summary>
    public bool HasFilter { get; init; }

    /// <summary>True when an insert of a duplicate key is ignored with a warning instead of failing.</summary>
    public bool IgnoreDuplicateKeys { get; init; }

    public bool IsDisabled { get; init; }

    public bool IsDescending(ColumnModel column) =>
        DescendingColumns.Contains(column.Name, StringComparer.OrdinalIgnoreCase);
}
