namespace Voot.CodeGen.Domain.Schema;

/// <summary>
/// A single column of a table. Replaces CodeSmith's <c>SchemaExplorer.ColumnSchema</c>.
/// </summary>
public sealed class ColumnModel
{
    public required string Name { get; init; }

    /// <summary>Zero-based position of the column within the table.</summary>
    public required int Ordinal { get; init; }

    /// <summary>The SQL Server native type, e.g. <c>nvarchar</c>.</summary>
    public required string NativeType { get; init; }

    public required SqlDataType DataType { get; init; }

    /// <summary>Character or byte length. <c>-1</c> represents MAX, <c>0</c> means not applicable.</summary>
    public int Size { get; init; }

    public int Precision { get; init; }

    public int Scale { get; init; }

    public bool AllowDbNull { get; init; }

    public bool IsIdentity { get; init; }

    public bool IsComputed { get; init; }

    public bool IsRowVersion { get; init; }

    public bool IsPrimaryKeyMember { get; init; }

    public bool IsForeignKeyMember { get; init; }

    public string? DefaultValue { get; init; }

    /// <summary>Name of the default constraint, or null when the column has none.</summary>
    public string? DefaultConstraintName { get; init; }

    /// <summary>
    /// The identity seed as the catalog prints it, e.g. <c>1000</c>; null when the column is not
    /// an identity or it was not read. Text, because a <c>numeric(38, 0)</c> identity can start
    /// beyond what <see cref="decimal"/> holds.
    /// </summary>
    public string? IdentitySeed { get; init; }

    /// <summary>The identity increment as the catalog prints it; null when not an identity or not read.</summary>
    public string? IdentityIncrement { get; init; }

    /// <summary>True when replication agents may insert explicit identity values (<c>NOT FOR REPLICATION</c>).</summary>
    public bool IdentityNotForReplication { get; init; }

    /// <summary>A computed column's expression as the catalog stores it, e.g. <c>([Qty]*[Price])</c>.</summary>
    public string? ComputedDefinition { get; init; }

    /// <summary>True when a computed column is stored rather than calculated on read.</summary>
    public bool IsPersisted { get; init; }

    /// <summary>
    /// The column's collation when it differs from the database default; null when it matches,
    /// or when the type has no collation.
    /// </summary>
    public string? Collation { get; init; }

    /// <summary>
    /// Schema of a user-defined type — an alias type or a CLR type — or null for a built-in
    /// type. <see cref="NativeType"/> then holds the user-defined type's own name.
    /// </summary>
    public string? UserTypeSchema { get; init; }

    /// <summary>Schema of a typed <c>xml</c> column's XML schema collection; null for untyped xml.</summary>
    public string? XmlCollectionSchema { get; init; }

    /// <summary>Name of a typed <c>xml</c> column's XML schema collection; null for untyped xml.</summary>
    public string? XmlCollectionName { get; init; }

    /// <summary>True when a typed <c>xml</c> column takes only a single-root document (<c>DOCUMENT</c>, not <c>CONTENT</c>).</summary>
    public bool IsXmlDocument { get; init; }

    public bool IsSparse { get; init; }

    /// <summary>True for an <c>xml COLUMN_SET FOR ALL_SPARSE_COLUMNS</c> column.</summary>
    public bool IsColumnSet { get; init; }

    public bool IsRowGuidColumn { get; init; }

    /// <summary>True when the column keeps its data in the file system (<c>FILESTREAM</c>).</summary>
    public bool IsFileStream { get; init; }

    /// <summary>The dynamic data masking function, e.g. <c>default()</c>; null when the column is not masked.</summary>
    public string? MaskingFunction { get; init; }

    /// <summary>How SQL Server fills a <c>GENERATED ALWAYS</c> column; <see cref="GeneratedAlwaysKind.None"/> otherwise.</summary>
    public GeneratedAlwaysKind GeneratedAlways { get; init; }

    /// <summary>True when <c>SELECT *</c> leaves the column out (<c>HIDDEN</c>).</summary>
    public bool IsHidden { get; init; }

    /// <summary>True when the column is encrypted with Always Encrypted.</summary>
    public bool IsEncrypted { get; init; }

    /// <summary>True for the internal columns SQL Server adds to graph node and edge tables.</summary>
    public bool IsGraphInternal { get; init; }

    /// <summary>
    /// For an internal graph column, the pseudo-column DDL names it by: <c>$node_id</c>,
    /// <c>$edge_id</c>, <c>$from_id</c> or <c>$to_id</c>. Several internal columns can stand for
    /// one pseudo-column, such as the object and row ids behind <c>$from_id</c>.
    /// </summary>
    public string? GraphPseudoColumn { get; init; }

    /// <summary>Name of the table this column belongs to; set by the schema reader.</summary>
    public string TableName { get; init; } = string.Empty;

    /// <summary>True when the type carries a meaningful length, so DDL and parameters need one.</summary>
    public bool HasLength => DataType is SqlDataType.Char or SqlDataType.NChar or SqlDataType.VarChar
        or SqlDataType.NVarChar or SqlDataType.Binary or SqlDataType.VarBinary;

    /// <summary>True when the type carries precision and scale.</summary>
    public bool HasPrecision => DataType is SqlDataType.Decimal;

    public bool IsMaxLength => Size == -1;

    public override string ToString() => $"{TableName}.{Name} ({NativeType})";
}
