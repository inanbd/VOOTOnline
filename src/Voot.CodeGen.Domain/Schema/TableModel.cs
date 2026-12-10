namespace Voot.CodeGen.Domain.Schema;

/// <summary>
/// A database table. Replaces CodeSmith's <c>SchemaExplorer.TableSchema</c>.
/// </summary>
public sealed class TableModel
{
    public required string Name { get; init; }

    /// <summary>Schema/owner, e.g. <c>dbo</c>.</summary>
    public required string Owner { get; init; }

    public required IReadOnlyList<ColumnModel> Columns { get; init; }

    /// <summary>Null when the table has no primary key; such tables are skipped by the generator.</summary>
    public PrimaryKeyModel? PrimaryKey { get; init; }

    /// <summary>Foreign keys declared *on this table* (this table is the dependent side).</summary>
    public required IReadOnlyList<ForeignKeyModel> ForeignKeys { get; init; }

    public IReadOnlyList<IndexModel> Indexes { get; init; } = [];

    public IReadOnlyList<CheckConstraintModel> CheckConstraints { get; init; } = [];

    /// <summary>The table's part in system versioning, if any.</summary>
    public TemporalKind Temporal { get; init; }

    /// <summary>
    /// The other table of a system-versioning pair, as <c>(owner, name)</c>: the history table
    /// of a system-versioned table, or the system-versioned table a history table belongs to.
    /// </summary>
    public (string Owner, string Name)? TemporalPartner { get; init; }

    /// <summary>The <c>PERIOD FOR SYSTEM_TIME</c> start and end columns of a system-versioned table.</summary>
    public (string Start, string End)? SystemTimePeriod { get; init; }

    /// <summary>
    /// How long a system-versioned table keeps its history, as the catalog states it, such as
    /// <c>(6, "MONTH")</c>; null when it keeps it forever.
    /// </summary>
    public (int Count, string Unit)? HistoryRetention { get; init; }

    /// <summary>Special kinds of table, such as memory-optimized or graph tables.</summary>
    public TableFeatures Features { get; init; }

    public bool HasPrimaryKey => PrimaryKey is not null;

    public IEnumerable<ColumnModel> NonPrimaryKeyColumns => Columns.Where(c => !c.IsPrimaryKeyMember);

    public IEnumerable<ColumnModel> ForeignKeyColumns => Columns.Where(c => c.IsForeignKeyMember);

    public ColumnModel? FindColumn(string name) =>
        Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Fully qualified, bracket-quoted name for use in T-SQL.</summary>
    public string QualifiedName => $"[{Owner}].[{Name}]";

    public override string ToString() => QualifiedName;
}
