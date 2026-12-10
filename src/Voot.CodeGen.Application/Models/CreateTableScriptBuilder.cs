using System.Globalization;
using System.Text;
using Voot.CodeGen.Domain.Schema;

namespace Voot.CodeGen.Application.Models;

/// <summary>
/// Scripts a table as a <c>CREATE TABLE</c> statement from what the catalog says about it:
/// columns, identity, computed columns, defaults, the primary key, unique and check
/// constraints, foreign keys and indexes. Foreign keys and indexes follow as separate
/// statements, the way SQL Server Management Studio scripts them, so a table can be created
/// before the tables it references.
/// </summary>
public static class CreateTableScriptBuilder
{
    private const string Indent = "    ";

    public static string Build(TableModel table)
    {
        ArgumentNullException.ThrowIfNull(table);

        var name = QualifiedName(table.Owner, table.Name);
        var builder = new StringBuilder();

        builder.Append("-- CREATE TABLE for ").Append(name).Append('\n');
        builder.Append("-- Scripted from the database catalog. Permissions, triggers, extended properties\n");
        builder.Append("-- and storage options are not included.\n");
        builder.Append("SET ANSI_NULLS ON\nGO\nSET QUOTED_IDENTIFIER ON\nGO\n\n");

        var lines = new List<string>();
        lines.AddRange(table.Columns.Select(ColumnDefinition));

        if (table.PrimaryKey is { } primaryKey)
        {
            var keyIndex = table.Indexes.FirstOrDefault(i => i.IsPrimaryKey);
            lines.Add(
                $"CONSTRAINT {Quote(primaryKey.Name)} PRIMARY KEY{Clustering(keyIndex)} " +
                $"({KeyColumns(primaryKey.MemberColumns, keyIndex)})");
        }

        foreach (var unique in table.Indexes.Where(i => i.IsUniqueConstraint && !i.IsPrimaryKey))
        {
            lines.Add($"CONSTRAINT {Quote(unique.Name)} UNIQUE{Clustering(unique)} ({KeyColumns(unique.MemberColumns, unique)})");
        }

        foreach (var check in table.CheckConstraints)
        {
            lines.Add($"CONSTRAINT {Quote(check.Name)} CHECK {Parenthesised(check.Definition)}");
        }

        builder.Append("CREATE TABLE ").Append(name).Append('\n');
        builder.Append("(\n");

        for (var i = 0; i < lines.Count; i++)
        {
            builder.Append(Indent).Append(lines[i]);
            builder.Append(i < lines.Count - 1 ? ",\n" : "\n");
        }

        builder.Append(");\nGO\n");

        foreach (var foreignKey in table.ForeignKeys)
        {
            builder.Append('\n').Append(ForeignKeyStatement(name, foreignKey)).Append("\nGO\n");
        }

        foreach (var index in table.Indexes.Where(i => !i.IsPrimaryKey && !i.IsUniqueConstraint))
        {
            builder.Append('\n').Append(IndexStatement(name, index)).Append('\n');
        }

        return builder.ToString();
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

        text.Append(' ').Append(DeclaredType(column));

        if (!string.IsNullOrWhiteSpace(column.Collation))
        {
            text.Append(" COLLATE ").Append(column.Collation);
        }

        if (column.IsIdentity)
        {
            text.Append(" IDENTITY");

            if (column.IdentitySeed is { } seed && column.IdentityIncrement is { } increment)
            {
                text.Append('(')
                    .Append(seed.ToString("0", CultureInfo.InvariantCulture))
                    .Append(',')
                    .Append(increment.ToString("0", CultureInfo.InvariantCulture))
                    .Append(')');
            }
        }

        text.Append(column.AllowDbNull ? " NULL" : " NOT NULL");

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
    /// seconds precision of <c>datetime2</c>, <c>datetimeoffset</c> and <c>time</c>, so the
    /// script recreates the column exactly.
    /// </summary>
    internal static string DeclaredType(ColumnModel column)
    {
        var native = column.NativeType.ToLowerInvariant();

        return native switch
        {
            "datetime2" or "datetimeoffset" or "time" =>
                $"{native}({column.Scale.ToString(CultureInfo.InvariantCulture)})",
            "float" when column.Precision is > 0 and < 53 =>
                $"float({column.Precision.ToString(CultureInfo.InvariantCulture)})",
            _ => SchemaFormat.SqlType(column)
        };
    }

    private static string ForeignKeyStatement(string tableName, ForeignKeyModel foreignKey)
    {
        var referenced = foreignKey.PrimaryKeyTableOwner is { Length: > 0 } owner
            ? QualifiedName(owner, foreignKey.PrimaryKeyTableName)
            : Quote(foreignKey.PrimaryKeyTableName);

        var text = new StringBuilder();
        text.Append("ALTER TABLE ").Append(tableName)
            .Append(" ADD CONSTRAINT ").Append(Quote(foreignKey.Name))
            .Append('\n').Append(Indent).Append("FOREIGN KEY (").Append(ColumnList(foreignKey.ForeignKeyMemberColumns)).Append(')')
            .Append('\n').Append(Indent).Append("REFERENCES ").Append(referenced)
            .Append(" (").Append(ColumnList(foreignKey.PrimaryKeyMemberColumns)).Append(')');

        if (foreignKey.DeleteAction != ReferentialAction.NoAction)
        {
            text.Append('\n').Append(Indent).Append("ON DELETE ").Append(Describe(foreignKey.DeleteAction));
        }

        if (foreignKey.UpdateAction != ReferentialAction.NoAction)
        {
            text.Append('\n').Append(Indent).Append("ON UPDATE ").Append(Describe(foreignKey.UpdateAction));
        }

        return text.Append(';').ToString();
    }

    private static string IndexStatement(string tableName, IndexModel index)
    {
        if (index.TypeDescription is "CLUSTERED COLUMNSTORE")
        {
            // A clustered columnstore index covers every column, so it takes no column list.
            return $"CREATE CLUSTERED COLUMNSTORE INDEX {Quote(index.Name)} ON {tableName};\nGO";
        }

        if (index.TypeDescription is "NONCLUSTERED COLUMNSTORE")
        {
            // The catalog lists a columnstore index's columns as included columns, not keys.
            var columns = index.MemberColumns.Concat(index.IncludedColumns).ToList();
            var statement = new StringBuilder("CREATE NONCLUSTERED COLUMNSTORE INDEX ")
                .Append(Quote(index.Name)).Append(" ON ").Append(tableName)
                .Append(" (").Append(ColumnList(columns)).Append(')');

            if (!string.IsNullOrWhiteSpace(index.FilterDefinition))
            {
                statement.Append(" WHERE ").Append(index.FilterDefinition);
            }

            return statement.Append(";\nGO").ToString();
        }

        // XML, spatial, hash and other index types have their own syntax and options;
        // scripting them as a plain index would produce something wrong.
        if (index.TypeDescription is { } type && type is not ("CLUSTERED" or "NONCLUSTERED"))
        {
            return $"-- Index {Quote(index.Name)} ({type.ToLowerInvariant()}) is not scripted here.";
        }

        var text = new StringBuilder("CREATE ");

        if (index.IsUnique)
        {
            text.Append("UNIQUE ");
        }

        text.Append(index.IsClustered ? "CLUSTERED" : "NONCLUSTERED")
            .Append(" INDEX ").Append(Quote(index.Name))
            .Append(" ON ").Append(tableName)
            .Append(" (").Append(KeyColumns(index.MemberColumns, index)).Append(')');

        if (index.IncludedColumns.Count > 0)
        {
            text.Append(" INCLUDE (").Append(ColumnList(index.IncludedColumns)).Append(')');
        }

        if (!string.IsNullOrWhiteSpace(index.FilterDefinition))
        {
            text.Append(" WHERE ").Append(index.FilterDefinition);
        }

        return text.Append(";\nGO").ToString();
    }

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

    private static string KeyColumns(IEnumerable<ColumnModel> columns, IndexModel? index) =>
        string.Join(", ", columns.Select(c =>
            Quote(c.Name) + (index is not null && index.IsDescending(c) ? " DESC" : " ASC")));

    private static string ColumnList(IEnumerable<ColumnModel> columns) =>
        string.Join(", ", columns.Select(c => Quote(c.Name)));

    private static string Describe(ReferentialAction action) => action switch
    {
        ReferentialAction.Cascade => "CASCADE",
        ReferentialAction.SetNull => "SET NULL",
        ReferentialAction.SetDefault => "SET DEFAULT",
        _ => "NO ACTION"
    };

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
}
