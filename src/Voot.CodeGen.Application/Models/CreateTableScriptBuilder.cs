using System.Text;
using System.Text.RegularExpressions;
using Voot.CodeGen.Domain.Schema;

namespace Voot.CodeGen.Application.Models;

/// <summary>
/// Scripts a table as a <c>CREATE TABLE</c> statement from what the catalog says about it:
/// columns, identity, computed columns, defaults, the primary key, unique and check
/// constraints, system versioning, indexes and foreign keys. Indexes and foreign keys follow
/// as separate statements, the way SQL Server Management Studio scripts them, so a table can
/// be created before the tables it references. What the script cannot reproduce is listed in
/// its header rather than silently dropped.
/// </summary>
public static partial class CreateTableScriptBuilder
{
    private const string Indent = "    ";

    public static string Build(TableModel table)
    {
        ArgumentNullException.ThrowIfNull(table);

        var name = QualifiedName(table.Owner, table.Name);
        var notes = new List<string>();
        var hidden = new List<string>();
        var dependents = new List<string>();
        var lines = new List<string>();
        var scripted = new ScriptedColumns(table);

        foreach (var column in table.Columns)
        {
            if (column.IsGraphInternal)
            {
                // AS NODE / AS EDGE below adds these back.
                continue;
            }

            if (column.GeneratedAlways is not (GeneratedAlwaysKind.None or GeneratedAlwaysKind.RowStart or GeneratedAlwaysKind.RowEnd))
            {
                // Ledger columns; only a ledger table may declare them. The ledger note covers it.
                continue;
            }

            if (column.IsComputed && string.IsNullOrWhiteSpace(column.ComputedDefinition))
            {
                hidden.Add($"computed column {Quote(column.Name)} (left out)");
                continue;
            }

            if (column.DefaultConstraintName is { } defaultName && string.IsNullOrWhiteSpace(column.DefaultValue))
            {
                hidden.Add($"default {Quote(defaultName)} on {Quote(column.Name)} (left out)");
            }

            if (column.IsEncrypted)
            {
                notes.Add($"{Quote(column.Name)} is encrypted with Always Encrypted; its encryption is not scripted.");
            }

            lines.Add(ColumnDefinition(column));
            scripted.Add(column);
        }

        // Indexes the script creates, so only those are disabled at the end.
        var created = new List<IndexModel>();

        if (table.PrimaryKey is { } primaryKey)
        {
            var keyIndex = table.Indexes.FirstOrDefault(i => i.IsPrimaryKey);

            if (scripted.KeyList(primaryKey.MemberColumns, keyIndex) is { } keyColumns)
            {
                lines.Add(
                    $"CONSTRAINT {Quote(primaryKey.Name)} PRIMARY KEY{Clustering(keyIndex)} " +
                    $"({keyColumns}){IndexOptions(keyIndex)}");

                if (keyIndex is not null)
                {
                    created.Add(keyIndex);
                }
            }
            else
            {
                dependents.Add($"primary key {Quote(primaryKey.Name)}");
            }
        }

        foreach (var unique in table.Indexes.Where(i => i.IsUniqueConstraint && !i.IsPrimaryKey))
        {
            if (scripted.KeyList(unique.MemberColumns, unique) is { } keyColumns)
            {
                lines.Add(
                    $"CONSTRAINT {Quote(unique.Name)} UNIQUE{Clustering(unique)} " +
                    $"({keyColumns}){IndexOptions(unique)}");
                created.Add(unique);
            }
            else
            {
                dependents.Add($"unique constraint {Quote(unique.Name)}");
            }
        }

        var disabledChecks = new List<CheckConstraintModel>();

        foreach (var check in table.CheckConstraints)
        {
            if (string.IsNullOrWhiteSpace(check.Definition))
            {
                hidden.Add($"check constraint {Quote(check.Name)} (left out)");
                continue;
            }

            lines.Add(
                $"CONSTRAINT {Quote(check.Name)} CHECK{(check.NotForReplication ? " NOT FOR REPLICATION" : "")} " +
                Parenthesised(check.Definition));

            if (check.IsDisabled)
            {
                disabledChecks.Add(check);
            }
        }

        if (table.SystemTimePeriod is { } period)
        {
            lines.Add($"PERIOD FOR SYSTEM_TIME ({Quote(period.Start)}, {Quote(period.End)})");
        }

        AddTableNotes(table, notes);

        // Indexes before foreign keys: a foreign key may reference a unique index, and the
        // clustered index first, so the others are not rebuilt when it is created.
        var indexStatements = new List<string>();

        foreach (var index in table.Indexes
                     .Where(i => !i.IsPrimaryKey && !i.IsUniqueConstraint)
                     .OrderByDescending(i => i.IsClustered || i.TypeDescription is "CLUSTERED COLUMNSTORE"))
        {
            if (index.Name.StartsWith("GRAPH_UNIQUE_INDEX_", StringComparison.OrdinalIgnoreCase) &&
                index.MemberColumns.Any(c => c.IsGraphInternal))
            {
                // AS NODE / AS EDGE creates this one itself.
                continue;
            }

            if (index.TypeDescription is { } type && !IsScriptableIndexType(type))
            {
                // XML, spatial, hash and other index types have their own syntax and options;
                // scripting them as a plain index would produce something wrong.
                indexStatements.Add(
                    $"-- Index {SchemaFormat.CommentText(Quote(index.Name))} ({SchemaFormat.CommentText(type.ToLowerInvariant())}) is not scripted here.");
                continue;
            }

            if (index.HasFilter && string.IsNullOrWhiteSpace(index.FilterDefinition))
            {
                indexStatements.Add(
                    $"-- Index {SchemaFormat.CommentText(Quote(index.Name))} is filtered, and this login may not see its filter, so it is not scripted.");
                continue;
            }

            if (IndexStatement(name, index, scripted) is { } statement)
            {
                indexStatements.Add(statement);
                created.Add(index);
            }
            else
            {
                dependents.Add($"index {Quote(index.Name)}");
            }
        }

        var foreignKeyStatements = new List<string>();

        foreach (var foreignKey in table.ForeignKeys)
        {
            if (ForeignKeyStatement(name, table, foreignKey, scripted) is { } statement)
            {
                foreignKeyStatements.Add(foreignKey.IsDisabled
                    ? statement + "\nGO\n" + NoCheck(name, foreignKey.Name)
                    : statement + "\nGO");
            }
            else
            {
                dependents.Add($"foreign key {Quote(foreignKey.Name)}");
            }
        }

        foreach (var key in created.Where(i => i.IsDisabled && (i.IsPrimaryKey || i.IsUniqueConstraint || i.IsUnique)))
        {
            notes.Add($"{Quote(key.Name)} is disabled in the database, so the script disables it last. A foreign key " +
                      $"can reference it only while it is enabled: ALTER INDEX {Quote(key.Name)} ON {name} REBUILD enables it.");
        }

        var builder = new StringBuilder();
        builder.Append("-- CREATE TABLE for ").Append(SchemaFormat.CommentText(name)).Append('\n');
        builder.Append("-- Scripted from the database catalog. Permissions, triggers, extended properties\n");
        builder.Append("-- and storage options (filegroups, partitioning, compression) are not included.\n");

        foreach (var note in notes)
        {
            builder.Append("-- Note: ").Append(SchemaFormat.CommentText(note)).Append('\n');
        }

        if (hidden.Count > 0)
        {
            builder.Append("-- This login may not see some definitions (it needs VIEW DEFINITION), so these are\n");
            builder.Append("-- not scripted:\n");

            foreach (var item in hidden)
            {
                builder.Append("--   ").Append(SchemaFormat.CommentText(item)).Append('\n');
            }
        }

        if (dependents.Count > 0)
        {
            builder.Append("-- These use a column this script leaves out, so they are not scripted either:\n");

            foreach (var item in dependents)
            {
                builder.Append("--   ").Append(SchemaFormat.CommentText(item)).Append('\n');
            }
        }

        builder.Append("SET ANSI_NULLS ON\nGO\nSET QUOTED_IDENTIFIER ON\nGO\n\n");

        builder.Append("CREATE TABLE ").Append(name);

        // An edge table can have no columns of its own; SQL Server rejects an empty list.
        if (lines.Count > 0)
        {
            builder.Append("\n(\n");

            for (var i = 0; i < lines.Count; i++)
            {
                builder.Append(Indent).Append(lines[i]);
                builder.Append(i < lines.Count - 1 ? ",\n" : "\n");
            }

            builder.Append(')');
        }

        if (table.Features.HasFlag(TableFeatures.GraphNode))
        {
            builder.Append(" AS NODE");
        }
        else if (table.Features.HasFlag(TableFeatures.GraphEdge))
        {
            builder.Append(" AS EDGE");
        }

        if (table.Temporal == TemporalKind.SystemVersioned && table.TemporalPartner is { } history)
        {
            builder.Append('\n').Append("WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = ")
                .Append(QualifiedName(history.Owner, history.Name));

            if (RetentionPeriod(table.HistoryRetention) is { } retention)
            {
                builder.Append(", HISTORY_RETENTION_PERIOD = ").Append(retention);
            }

            builder.Append("))");
        }

        builder.Append(";\nGO\n");

        foreach (var check in disabledChecks)
        {
            builder.Append('\n').Append(NoCheck(name, check.Name)).Append('\n');
        }

        foreach (var statement in indexStatements.Concat(foreignKeyStatements))
        {
            builder.Append('\n').Append(statement).Append('\n');
        }

        // Last, so the foreign keys are created first. Disabling a clustered index disables the
        // others too, so it goes after them.
        foreach (var index in created.Where(i => i.IsDisabled).OrderBy(i => i.IsClustered))
        {
            builder.Append('\n').Append("ALTER INDEX ").Append(Quote(index.Name)).Append(" ON ").Append(name)
                .Append(" DISABLE;\nGO\n");
        }

        return builder.ToString();
    }

    private static bool IsScriptableIndexType(string type) =>
        type is "CLUSTERED" or "NONCLUSTERED" or "CLUSTERED COLUMNSTORE" or "NONCLUSTERED COLUMNSTORE";

    /// <summary>
    /// <c>6 MONTHS</c> for a finite history retention, or null for none or a unit the script
    /// does not know.
    /// </summary>
    private static string? RetentionPeriod((int Count, string Unit)? retention) =>
        retention is { Count: > 0 } r && r.Unit.ToUpperInvariant() is "DAY" or "WEEK" or "MONTH" or "YEAR"
            ? $"{r.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)} " +
              $"{r.Unit.ToUpperInvariant()}{(r.Count == 1 ? "" : "S")}"
            : null;

    /// <summary>
    /// How the script refers to the table's columns: by name for the columns it declares, and
    /// by pseudo-column (<c>$from_id</c> and so on) for the internal graph columns AS NODE and
    /// AS EDGE add back. A column it leaves out has no reference, so anything that uses it is
    /// left out too.
    /// </summary>
    private sealed class ScriptedColumns(TableModel table)
    {
        private readonly HashSet<string> _declared = new(StringComparer.Ordinal);

        private bool IsGraphTable => (table.Features & (TableFeatures.GraphNode | TableFeatures.GraphEdge)) != 0;

        public void Add(ColumnModel column) => _declared.Add(column.Name);

        /// <summary>
        /// The columns as the script names them, with the internal columns behind one
        /// pseudo-column folded into it, or null if any of them is not in the script.
        /// </summary>
        public List<(string Text, ColumnModel Column)>? Resolve(IEnumerable<ColumnModel> columns)
        {
            var result = new List<(string Text, ColumnModel Column)>();

            foreach (var column in columns)
            {
                if (_declared.Contains(column.Name))
                {
                    result.Add((Quote(column.Name), column));
                }
                else if (column.IsGraphInternal && column.GraphPseudoColumn is { } pseudo && IsGraphTable)
                {
                    if (result.Count == 0 || result[^1].Text != pseudo)
                    {
                        result.Add((pseudo, column));
                    }
                }
                else
                {
                    return null;
                }
            }

            return result;
        }

        public string? List(IEnumerable<ColumnModel> columns) =>
            Resolve(columns) is { } resolved ? string.Join(", ", resolved.Select(r => r.Text)) : null;

        public string? KeyList(IEnumerable<ColumnModel> columns, IndexModel? index) =>
            Resolve(columns) is { } resolved
                ? string.Join(", ", resolved.Select(r =>
                    r.Text + (index is not null && index.IsDescending(r.Column) ? " DESC" : " ASC")))
                : null;
    }

    private static void AddTableNotes(TableModel table, List<string> notes)
    {
        if (table.Temporal == TemporalKind.History && table.TemporalPartner is { } versioned)
        {
            var owner = QualifiedName(versioned.Owner, versioned.Name);
            notes.Add($"this is the history table of {owner}. Creating {owner} with system versioning creates it " +
                      "when it does not exist, so this script is needed only to create it ahead of time.");
        }

        if (table.Features.HasFlag(TableFeatures.MemoryOptimized))
        {
            notes.Add("this is a memory-optimized table. Its MEMORY_OPTIMIZED and DURABILITY options are not " +
                      "scripted, so this script creates a disk-based table.");
        }

        if (table.Features.HasFlag(TableFeatures.Ledger))
        {
            notes.Add("this is a ledger table. The LEDGER option and its ledger columns are not scripted, so " +
                      "this script creates an ordinary table.");
        }

        if (table.Features.HasFlag(TableFeatures.GraphEdge))
        {
            notes.Add("edge constraints of this edge table are not scripted.");
        }
    }

    /// <summary>One column as it appears inside <c>CREATE TABLE</c>.</summary>
    internal static string ColumnDefinition(ColumnModel column)
    {
        ArgumentNullException.ThrowIfNull(column);

        var text = new StringBuilder(Quote(column.Name));

        if (column.IsComputed && !string.IsNullOrWhiteSpace(column.ComputedDefinition))
        {
            text.Append(" AS ").Append(Parenthesised(column.ComputedDefinition));

            if (column.IsPersisted)
            {
                text.Append(" PERSISTED");

                // Only a persisted computed column can be declared NOT NULL.
                if (!column.AllowDbNull)
                {
                    text.Append(" NOT NULL");
                }
            }

            return text.ToString();
        }

        if (column.IsColumnSet)
        {
            // A column set is always a nullable xml column and takes no other options.
            return text.Append(" xml COLUMN_SET FOR ALL_SPARSE_COLUMNS").ToString();
        }

        text.Append(' ').Append(DeclaredType(column));

        if (column.IsFileStream)
        {
            text.Append(" FILESTREAM");
        }

        if (!string.IsNullOrWhiteSpace(column.Collation))
        {
            text.Append(" COLLATE ").Append(column.Collation);
        }

        if (column.IsSparse)
        {
            text.Append(" SPARSE");
        }

        if (!string.IsNullOrWhiteSpace(column.MaskingFunction))
        {
            text.Append(" MASKED WITH (FUNCTION = ").Append(MaskingLiteral(column.MaskingFunction)).Append(')');
        }

        if (column.GeneratedAlways is GeneratedAlwaysKind.RowStart or GeneratedAlwaysKind.RowEnd)
        {
            text.Append(" GENERATED ALWAYS AS ROW ")
                .Append(column.GeneratedAlways == GeneratedAlwaysKind.RowStart ? "START" : "END");

            if (column.IsHidden)
            {
                text.Append(" HIDDEN");
            }
        }

        if (column.IsIdentity)
        {
            text.Append(" IDENTITY");

            if (IsWholeNumber(column.IdentitySeed) && IsWholeNumber(column.IdentityIncrement))
            {
                text.Append('(').Append(column.IdentitySeed).Append(',').Append(column.IdentityIncrement).Append(')');
            }

            if (column.IdentityNotForReplication)
            {
                text.Append(" NOT FOR REPLICATION");
            }
        }

        text.Append(column.AllowDbNull ? " NULL" : " NOT NULL");

        if (column.IsRowGuidColumn)
        {
            text.Append(" ROWGUIDCOL");
        }

        if (!string.IsNullOrWhiteSpace(column.DefaultValue))
        {
            if (!string.IsNullOrWhiteSpace(column.DefaultConstraintName))
            {
                text.Append(" CONSTRAINT ").Append(Quote(column.DefaultConstraintName));
            }

            text.Append(" DEFAULT ").Append(Parenthesised(column.DefaultValue));
        }

        return text.ToString();
    }

    /// <summary>
    /// The type as it is declared. Unlike the browser's short form, this keeps the fractional
    /// seconds precision of <c>datetime2</c>, <c>datetimeoffset</c> and <c>time</c>, the schema of
    /// a user-defined type, and the schema collection of typed xml, so the script recreates the
    /// column exactly.
    /// </summary>
    internal static string DeclaredType(ColumnModel column)
    {
        if (column.UserTypeSchema is { Length: > 0 } typeSchema)
        {
            // An alias or CLR type carries its own length and precision.
            return QualifiedName(typeSchema, column.NativeType);
        }

        var native = column.NativeType.ToLowerInvariant();

        return native switch
        {
            "datetime2" or "datetimeoffset" or "time" =>
                $"{native}({column.Scale.ToString(System.Globalization.CultureInfo.InvariantCulture)})",
            "float" when column.Precision is > 0 and < 53 =>
                $"float({column.Precision.ToString(System.Globalization.CultureInfo.InvariantCulture)})",
            "xml" when column is { XmlCollectionSchema: { Length: > 0 } schema, XmlCollectionName: { Length: > 0 } collection } =>
                $"xml({(column.IsXmlDocument ? "DOCUMENT" : "CONTENT")} {QualifiedName(schema, collection)})",
            _ => SchemaFormat.SqlType(column)
        };
    }

    private static string? ForeignKeyStatement(string tableName, TableModel table, ForeignKeyModel foreignKey, ScriptedColumns scripted)
    {
        var referencesItself =
            string.Equals(foreignKey.PrimaryKeyTableName, table.Name, StringComparison.Ordinal) &&
            (foreignKey.PrimaryKeyTableOwner is not { Length: > 0 } referencedOwner ||
             string.Equals(referencedOwner, table.Owner, StringComparison.Ordinal));

        var columns = scripted.List(foreignKey.ForeignKeyMemberColumns);
        var referencedColumns = referencesItself
            ? scripted.List(foreignKey.PrimaryKeyMemberColumns)
            : ColumnList(foreignKey.PrimaryKeyMemberColumns);

        if (columns is null || referencedColumns is null)
        {
            return null;
        }

        var referenced = foreignKey.PrimaryKeyTableOwner is { Length: > 0 } owner
            ? QualifiedName(owner, foreignKey.PrimaryKeyTableName)
            : Quote(foreignKey.PrimaryKeyTableName);

        var text = new StringBuilder();
        text.Append("ALTER TABLE ").Append(tableName)
            .Append(" ADD CONSTRAINT ").Append(Quote(foreignKey.Name))
            .Append('\n').Append(Indent).Append("FOREIGN KEY (").Append(columns).Append(')')
            .Append('\n').Append(Indent).Append("REFERENCES ").Append(referenced)
            .Append(" (").Append(referencedColumns).Append(')');

        if (foreignKey.DeleteAction != ReferentialAction.NoAction)
        {
            text.Append('\n').Append(Indent).Append("ON DELETE ").Append(Describe(foreignKey.DeleteAction));
        }

        if (foreignKey.UpdateAction != ReferentialAction.NoAction)
        {
            text.Append('\n').Append(Indent).Append("ON UPDATE ").Append(Describe(foreignKey.UpdateAction));
        }

        if (foreignKey.NotForReplication)
        {
            text.Append('\n').Append(Indent).Append("NOT FOR REPLICATION");
        }

        return text.Append(';').ToString();
    }

    /// <summary>
    /// The statement that creates a clustered, nonclustered or columnstore index, or null when
    /// it uses a column the script leaves out.
    /// </summary>
    private static string? IndexStatement(string tableName, IndexModel index, ScriptedColumns scripted)
    {
        if (index.TypeDescription is "CLUSTERED COLUMNSTORE")
        {
            // A clustered columnstore index covers every column, so it takes no column list.
            return $"CREATE CLUSTERED COLUMNSTORE INDEX {Quote(index.Name)} ON {tableName};\nGO";
        }

        if (index.TypeDescription is "NONCLUSTERED COLUMNSTORE")
        {
            // The catalog lists a columnstore index's columns as included columns, not keys.
            if (scripted.List(index.MemberColumns.Concat(index.IncludedColumns)) is not { } columns)
            {
                return null;
            }

            var statement = new StringBuilder("CREATE NONCLUSTERED COLUMNSTORE INDEX ")
                .Append(Quote(index.Name)).Append(" ON ").Append(tableName)
                .Append(" (").Append(columns).Append(')');

            if (!string.IsNullOrWhiteSpace(index.FilterDefinition))
            {
                statement.Append(" WHERE ").Append(index.FilterDefinition);
            }

            return statement.Append(";\nGO").ToString();
        }

        var keyColumns = scripted.KeyList(index.MemberColumns, index);
        var included = index.IncludedColumns.Count > 0 ? scripted.List(index.IncludedColumns) : string.Empty;

        if (keyColumns is null || included is null)
        {
            return null;
        }

        var text = new StringBuilder("CREATE ");

        if (index.IsUnique)
        {
            text.Append("UNIQUE ");
        }

        text.Append(index.IsClustered ? "CLUSTERED" : "NONCLUSTERED")
            .Append(" INDEX ").Append(Quote(index.Name))
            .Append(" ON ").Append(tableName)
            .Append(" (").Append(keyColumns).Append(')');

        if (included.Length > 0)
        {
            text.Append(" INCLUDE (").Append(included).Append(')');
        }

        if (!string.IsNullOrWhiteSpace(index.FilterDefinition))
        {
            text.Append(" WHERE ").Append(index.FilterDefinition);
        }

        return text.Append(IndexOptions(index)).Append(";\nGO").ToString();
    }

    /// <summary>The <c>WITH (...)</c> options that change behaviour rather than storage.</summary>
    private static string IndexOptions(IndexModel? index) =>
        index is { IgnoreDuplicateKeys: true } ? " WITH (IGNORE_DUP_KEY = ON)" : string.Empty;

    private static string NoCheck(string tableName, string constraintName) =>
        $"ALTER TABLE {tableName} NOCHECK CONSTRAINT {Quote(constraintName)};\nGO";

    /// <summary>
    /// <c> CLUSTERED</c> or <c> NONCLUSTERED</c> when the backing index is known; otherwise
    /// nothing, leaving the server's default.
    /// </summary>
    private static string Clustering(IndexModel? index) => index switch
    {
        null => string.Empty,
        { IsClustered: true } => " CLUSTERED",
        _ => " NONCLUSTERED"
    };

    private static string ColumnList(IEnumerable<ColumnModel> columns) =>
        string.Join(", ", columns.Select(c => Quote(c.Name)));

    private static string Describe(ReferentialAction action) => action switch
    {
        ReferentialAction.Cascade => "CASCADE",
        ReferentialAction.SetNull => "SET NULL",
        ReferentialAction.SetDefault => "SET DEFAULT",
        _ => "NO ACTION"
    };

    private static bool IsWholeNumber(string? value) => value is not null && WholeNumber().IsMatch(value);

    /// <summary>
    /// The catalog keeps defaults, checks and computed expressions wrapped in parentheses.
    /// Anything that is not (a hand-built model) is wrapped so the statement still parses.
    /// </summary>
    private static string Parenthesised(string expression)
    {
        var trimmed = expression.Trim();
        return IsWrapped(trimmed) ? trimmed : $"({trimmed})";
    }

    /// <summary>True when the first parenthesis closes at the very end, so "(a) + (b)" is not wrapped.</summary>
    private static bool IsWrapped(string value)
    {
        if (value.Length < 2 || value[0] != '(' || value[^1] != ')')
        {
            return false;
        }

        var depth = 0;

        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '(')
            {
                depth++;
            }
            else if (value[i] == ')' && --depth == 0)
            {
                return i == value.Length - 1;
            }
        }

        return false;
    }

    private static string QualifiedName(string owner, string name) => $"{Quote(owner)}.{Quote(name)}";

    /// <summary>Brackets an identifier, doubling any closing bracket inside it.</summary>
    internal static string Quote(string identifier) => "[" + identifier.Replace("]", "]]", StringComparison.Ordinal) + "]";

    /// <summary>
    /// The catalog keeps a masking function as it appeared inside its string literal, quotes
    /// already doubled, so it goes back in as it is. A stray single quote, which the catalog
    /// never produces, is doubled so it cannot end the literal.
    /// </summary>
    private static string MaskingLiteral(string function) =>
        "'" + (QuotesArePaired(function) ? function : function.Replace("'", "''", StringComparison.Ordinal)) + "'";

    private static bool QuotesArePaired(string value)
    {
        var run = 0;

        foreach (var c in value)
        {
            if (c == '\'')
            {
                run++;
                continue;
            }

            if (run % 2 != 0)
            {
                return false;
            }

            run = 0;
        }

        return run % 2 == 0;
    }

    [GeneratedRegex(@"^-?[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex WholeNumber();
}
