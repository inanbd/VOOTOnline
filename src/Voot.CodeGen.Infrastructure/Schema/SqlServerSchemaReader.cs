using Dapper;
using Microsoft.Data.SqlClient;
using Voot.CodeGen.Application.Abstractions;
using Voot.CodeGen.Application.Models;
using Voot.CodeGen.Domain.Schema;

namespace Voot.CodeGen.Infrastructure.Schema;

/// <summary>
/// Reads table, column, key and index metadata from SQL Server's catalog views into the
/// generator's schema model. This is the replacement for CodeSmith's SchemaExplorer provider.
/// </summary>
public sealed class SqlServerSchemaReader : ISchemaReader
{
    public async Task<string?> TestConnectionAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(cancellationToken);
            await connection.ExecuteScalarAsync<int>(new CommandDefinition("SELECT 1", cancellationToken: cancellationToken));
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public async Task<IReadOnlyList<TableSummary>> ListTablesAsync(
        string connectionString, CancellationToken cancellationToken = default)
    {
        // One pass over the catalog: enough for the picker, without the column, key and index
        // reads that a full ReadAsync does.
        const string sql = """
            SELECT
                s.name AS Owner,
                t.name AS Name,
                (SELECT COUNT(*) FROM sys.columns c WHERE c.object_id = t.object_id) AS ColumnCount,
                CAST(CASE WHEN EXISTS (
                    SELECT 1 FROM sys.key_constraints kc
                    WHERE kc.parent_object_id = t.object_id AND kc.type = 'PK'
                ) THEN 1 ELSE 0 END AS bit) AS HasPrimaryKey
            FROM sys.tables t
            INNER JOIN sys.schemas s ON s.schema_id = t.schema_id
            WHERE t.is_ms_shipped = 0
            ORDER BY s.name, t.name;
            """;

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        var rows = await connection.QueryAsync<TableSummaryRow>(
            new CommandDefinition(sql, cancellationToken: cancellationToken));

        return [.. rows.Select(r => new TableSummary(r.Owner, r.Name, r.ColumnCount, r.HasPrimaryKey))];
    }

    /// <summary>Dapper maps by column name, which rules out projecting straight into the record struct.</summary>
    private sealed record TableSummaryRow(string Owner, string Name, int ColumnCount, bool HasPrimaryKey);

    public async Task<DatabaseModel> ReadAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        var features = await ReadCatalogFeaturesAsync(connection, cancellationToken);
        var columns = await ReadColumnsAsync(connection, features, cancellationToken);
        var primaryKeys = await ReadPrimaryKeysAsync(connection, cancellationToken);
        var foreignKeys = await ReadForeignKeysAsync(connection, cancellationToken);
        var indexes = await ReadIndexesAsync(connection, cancellationToken);
        var checks = await ReadCheckConstraintsAsync(connection, cancellationToken);
        var options = await ReadTableOptionsAsync(connection, features, cancellationToken);

        var tables = BuildTables(columns, primaryKeys, foreignKeys, indexes, checks, options);

        return new DatabaseModel
        {
            Name = connection.Database,
            Tables = tables
        };
    }

    // ---- raw rows -------------------------------------------------------------------

    private sealed record ColumnRow(
        string SchemaName, string TableName, string ColumnName, int Ordinal, string NativeType,
        int MaxLength, byte Precision, byte Scale, bool IsNullable, bool IsIdentity, bool IsComputed,
        string? DefaultValue, string? DefaultConstraintName, string? IdentitySeed, string? IdentityIncrement,
        bool IdentityNotForReplication, string? ComputedDefinition, bool IsPersisted, string? Collation,
        string? UserTypeSchema, string? XmlCollectionSchema, string? XmlCollectionName, bool IsXmlDocument,
        bool IsSparse, bool IsColumnSet, bool IsRowGuidColumn, bool IsFileStream, string? MaskingFunction,
        int GeneratedAlways, bool IsHidden, bool IsEncrypted, bool IsGraphInternal, string? GraphPseudoColumn);

    /// <summary>
    /// Which newer catalog columns this server has, so one reader works from SQL Server 2012
    /// up: system versioning, masking and Always Encrypted (2016), graph tables (2017),
    /// ledger tables (2022), memory-optimized tables (2014) and history retention (2017).
    /// </summary>
    private sealed record CatalogFeatures(bool Temporal, bool Graph, bool Ledger, bool MemoryOptimized, bool HistoryRetention);

    private sealed record TableOptionsRow(
        string SchemaName, string TableName, int TemporalType, string? PartnerSchema, string? PartnerTable,
        string? PeriodStart, string? PeriodEnd, bool IsMemoryOptimized, bool IsNode, bool IsEdge, bool IsLedger,
        int? HistoryRetentionPeriod, string? HistoryRetentionUnit);

    private sealed record KeyRow(string SchemaName, string TableName, string ConstraintName, string ColumnName, int Ordinal);

    private sealed record ForeignKeyRow(
        string ConstraintName, string SchemaName, string TableName, string ColumnName,
        string ReferencedSchema, string ReferencedTable, string ReferencedColumn, int Ordinal,
        int DeleteAction, int UpdateAction, bool NotForReplication, bool IsDisabled);

    private sealed record IndexRow(
        string SchemaName, string TableName, string IndexName, string ColumnName, int Ordinal,
        bool IsUnique, bool IsPrimaryKey, bool IsClustered, bool IsIncluded, bool IsDescending,
        int ColumnPosition, bool IsUniqueConstraint, string? FilterDefinition, string TypeDescription,
        bool HasFilter, bool IgnoreDuplicateKeys, bool IsDisabled);

    // Definition is null when the login may not see definitions (no VIEW DEFINITION).
    private sealed record CheckRow(
        string SchemaName, string TableName, string ConstraintName, string? Definition,
        bool NotForReplication, bool IsDisabled);

    // ---- queries --------------------------------------------------------------------

    private static async Task<CatalogFeatures> ReadCatalogFeaturesAsync(SqlConnection connection, CancellationToken ct)
    {
        const string sql = """
            SELECT
                CAST(CASE WHEN COL_LENGTH('sys.columns', 'generated_always_type') IS NULL THEN 0 ELSE 1 END AS bit) AS Temporal,
                CAST(CASE WHEN COL_LENGTH('sys.columns', 'graph_type') IS NULL THEN 0 ELSE 1 END AS bit)            AS Graph,
                CAST(CASE WHEN COL_LENGTH('sys.tables', 'ledger_type') IS NULL THEN 0 ELSE 1 END AS bit)            AS Ledger,
                CAST(CASE WHEN COL_LENGTH('sys.tables', 'is_memory_optimized') IS NULL THEN 0 ELSE 1 END AS bit)    AS MemoryOptimized,
                CAST(CASE WHEN COL_LENGTH('sys.tables', 'history_retention_period') IS NULL THEN 0 ELSE 1 END AS bit) AS HistoryRetention;
            """;

        return await connection.QuerySingleAsync<CatalogFeatures>(new CommandDefinition(sql, cancellationToken: ct));
    }

    private static async Task<List<ColumnRow>> ReadColumnsAsync(
        SqlConnection connection, CatalogFeatures features, CancellationToken ct)
    {
        // Columns newer servers have, or a constant on older ones.
        var generatedAlways = features.Temporal ? "CAST(c.generated_always_type AS int)" : "0";
        var isHidden = features.Temporal ? "c.is_hidden" : "CAST(0 AS bit)";
        var maskingFunction = features.Temporal ? "mc.masking_function" : "CAST(NULL AS nvarchar(4000))";
        var maskedJoin = features.Temporal
            ? "LEFT JOIN sys.masked_columns mc ON mc.object_id = c.object_id AND mc.column_id = c.column_id"
            : string.Empty;
        var isEncrypted = features.Temporal
            ? "CAST(CASE WHEN c.encryption_type IS NULL THEN 0 ELSE 1 END AS bit)"
            : "CAST(0 AS bit)";
        var isGraphInternal = features.Graph
            ? "CAST(CASE WHEN c.graph_type IS NULL THEN 0 ELSE 1 END AS bit)"
            : "CAST(0 AS bit)";

        // graph_type: 1-2 the node or edge id, 3-5 the edge's from node, 6-8 its to node.
        var graphPseudoColumn = features.Graph
            ? """
              CASE
                  WHEN c.graph_type IN (1, 2) THEN CASE WHEN t.is_edge = 1 THEN N'$edge_id' ELSE N'$node_id' END
                  WHEN c.graph_type IN (3, 4, 5) THEN N'$from_id'
                  WHEN c.graph_type IN (6, 7, 8) THEN N'$to_id'
              END
              """
            : "CAST(NULL AS nvarchar(10))";

        // max_length is in bytes; nchar/nvarchar report double their character length, and -1 means MAX.
        // Identity seeds are read as text: a numeric(38, 0) identity can start beyond decimal's range.
        var sql = $"""
            SELECT
                s.name                                        AS SchemaName,
                t.name                                        AS TableName,
                c.name                                        AS ColumnName,
                c.column_id - 1                               AS Ordinal,
                ty.name                                       AS NativeType,
                CASE
                    WHEN c.max_length = -1 THEN -1
                    WHEN ty.name IN ('nchar', 'nvarchar') THEN c.max_length / 2
                    ELSE c.max_length
                END                                           AS MaxLength,
                c.precision                                   AS Precision,
                c.scale                                       AS Scale,
                c.is_nullable                                 AS IsNullable,
                c.is_identity                                 AS IsIdentity,
                c.is_computed                                 AS IsComputed,
                dc.definition                                 AS DefaultValue,
                dc.name                                       AS DefaultConstraintName,
                CONVERT(varchar(50), idc.seed_value)          AS IdentitySeed,
                CONVERT(varchar(50), idc.increment_value)     AS IdentityIncrement,
                CAST(ISNULL(idc.is_not_for_replication, 0) AS bit) AS IdentityNotForReplication,
                cc.definition                                 AS ComputedDefinition,
                CAST(ISNULL(cc.is_persisted, 0) AS bit)       AS IsPersisted,
                -- Only a collation that differs from the database's is worth declaring.
                CASE
                    WHEN c.collation_name IS NOT NULL
                     AND c.collation_name <> CONVERT(sysname, DATABASEPROPERTYEX(DB_NAME(), 'Collation'))
                    THEN c.collation_name
                END                                           AS Collation,
                CASE WHEN ty.is_user_defined = 1 THEN SCHEMA_NAME(ty.schema_id) END AS UserTypeSchema,
                SCHEMA_NAME(xsc.schema_id)                    AS XmlCollectionSchema,
                xsc.name                                      AS XmlCollectionName,
                c.is_xml_document                             AS IsXmlDocument,
                c.is_sparse                                   AS IsSparse,
                c.is_column_set                               AS IsColumnSet,
                c.is_rowguidcol                               AS IsRowGuidColumn,
                c.is_filestream                               AS IsFileStream,
                {maskingFunction} AS MaskingFunction,
                {generatedAlways} AS GeneratedAlways,
                {isHidden} AS IsHidden,
                {isEncrypted} AS IsEncrypted,
                {isGraphInternal} AS IsGraphInternal,
                {graphPseudoColumn} AS GraphPseudoColumn
            FROM sys.columns c
            INNER JOIN sys.tables t      ON t.object_id = c.object_id
            INNER JOIN sys.schemas s     ON s.schema_id = t.schema_id
            INNER JOIN sys.types ty      ON ty.user_type_id = c.user_type_id
            LEFT JOIN sys.default_constraints dc ON dc.object_id = c.default_object_id
            LEFT JOIN sys.identity_columns idc   ON idc.object_id = c.object_id AND idc.column_id = c.column_id
            LEFT JOIN sys.computed_columns cc    ON cc.object_id = c.object_id AND cc.column_id = c.column_id
            LEFT JOIN sys.xml_schema_collections xsc ON xsc.xml_collection_id = c.xml_collection_id AND c.xml_collection_id <> 0
            {maskedJoin}
            WHERE t.is_ms_shipped = 0
            ORDER BY s.name, t.name, c.column_id;
            """;

        return [.. await connection.QueryAsync<ColumnRow>(new CommandDefinition(sql, cancellationToken: ct))];
    }

    private static async Task<List<TableOptionsRow>> ReadTableOptionsAsync(
        SqlConnection connection, CatalogFeatures features, CancellationToken ct)
    {
        // Only tables with something special come back; on a server without these features
        // nothing does.
        if (!features.Temporal && !features.Graph && !features.Ledger && !features.MemoryOptimized)
        {
            return [];
        }

        var temporalType = features.Temporal ? "CAST(t.temporal_type AS int)" : "0";
        var partnerSchema = features.Temporal ? "COALESCE(SCHEMA_NAME(ht.schema_id), SCHEMA_NAME(vt.schema_id))" : "CAST(NULL AS sysname)";
        var partnerTable = features.Temporal ? "COALESCE(ht.name, vt.name)" : "CAST(NULL AS sysname)";
        var periodStart = features.Temporal ? "ps.name" : "CAST(NULL AS sysname)";
        var periodEnd = features.Temporal ? "pe.name" : "CAST(NULL AS sysname)";
        var temporalJoins = features.Temporal
            ? """
              LEFT JOIN sys.tables ht  ON ht.object_id = t.history_table_id
              LEFT JOIN sys.tables vt  ON vt.history_table_id = t.object_id
              LEFT JOIN sys.periods p  ON p.object_id = t.object_id
              LEFT JOIN sys.columns ps ON ps.object_id = p.object_id AND ps.column_id = p.start_column_id
              LEFT JOIN sys.columns pe ON pe.object_id = p.object_id AND pe.column_id = p.end_column_id
              """
            : string.Empty;
        var memoryOptimized = features.MemoryOptimized ? "t.is_memory_optimized" : "CAST(0 AS bit)";
        var isNode = features.Graph ? "t.is_node" : "CAST(0 AS bit)";
        var isEdge = features.Graph ? "t.is_edge" : "CAST(0 AS bit)";
        var isLedger = features.Ledger ? "CAST(CASE WHEN t.ledger_type = 0 THEN 0 ELSE 1 END AS bit)" : "CAST(0 AS bit)";

        // -1 (INFINITE) keeps history forever, which is the default and needs no option.
        var retentionPeriod = features.HistoryRetention
            ? "CASE WHEN t.history_retention_period > 0 THEN t.history_retention_period END"
            : "CAST(NULL AS int)";
        var retentionUnit = features.HistoryRetention
            ? "CASE WHEN t.history_retention_period > 0 THEN t.history_retention_period_unit_desc END"
            : "CAST(NULL AS nvarchar(60))";

        var sql = $"""
            SELECT *
            FROM (
                SELECT
                    s.name                AS SchemaName,
                    t.name                AS TableName,
                    {temporalType}        AS TemporalType,
                    {partnerSchema}       AS PartnerSchema,
                    {partnerTable}        AS PartnerTable,
                    {periodStart}         AS PeriodStart,
                    {periodEnd}           AS PeriodEnd,
                    {memoryOptimized}     AS IsMemoryOptimized,
                    {isNode}              AS IsNode,
                    {isEdge}              AS IsEdge,
                    {isLedger}            AS IsLedger,
                    {retentionPeriod}     AS HistoryRetentionPeriod,
                    {retentionUnit}       AS HistoryRetentionUnit
                FROM sys.tables t
                INNER JOIN sys.schemas s ON s.schema_id = t.schema_id
                {temporalJoins}
                WHERE t.is_ms_shipped = 0
            ) o
            -- A period can exist without system versioning, and its columns need it declared.
            WHERE o.TemporalType <> 0 OR o.PeriodStart IS NOT NULL
               OR o.IsMemoryOptimized = 1 OR o.IsNode = 1 OR o.IsEdge = 1 OR o.IsLedger = 1;
            """;

        return [.. await connection.QueryAsync<TableOptionsRow>(new CommandDefinition(sql, cancellationToken: ct))];
    }

    private static async Task<List<KeyRow>> ReadPrimaryKeysAsync(SqlConnection connection, CancellationToken ct)
    {
        const string sql = """
            SELECT
                s.name  AS SchemaName,
                t.name  AS TableName,
                kc.name AS ConstraintName,
                c.name  AS ColumnName,
                CAST(ic.key_ordinal AS int) AS Ordinal
            FROM sys.key_constraints kc
            INNER JOIN sys.tables t        ON t.object_id = kc.parent_object_id
            INNER JOIN sys.schemas s       ON s.schema_id = t.schema_id
            INNER JOIN sys.index_columns ic ON ic.object_id = kc.parent_object_id AND ic.index_id = kc.unique_index_id
            INNER JOIN sys.columns c       ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE kc.type = 'PK' AND t.is_ms_shipped = 0
            ORDER BY s.name, t.name, ic.key_ordinal;
            """;

        return [.. await connection.QueryAsync<KeyRow>(new CommandDefinition(sql, cancellationToken: ct))];
    }

    private static async Task<List<ForeignKeyRow>> ReadForeignKeysAsync(SqlConnection connection, CancellationToken ct)
    {
        const string sql = """
            SELECT
                fk.name        AS ConstraintName,
                s.name         AS SchemaName,
                t.name         AS TableName,
                c.name         AS ColumnName,
                rs.name        AS ReferencedSchema,
                rt.name        AS ReferencedTable,
                rc.name        AS ReferencedColumn,
                CAST(fkc.constraint_column_id AS int) AS Ordinal,
                CAST(fk.delete_referential_action AS int) AS DeleteAction,
                CAST(fk.update_referential_action AS int) AS UpdateAction,
                fk.is_not_for_replication AS NotForReplication,
                fk.is_disabled            AS IsDisabled
            FROM sys.foreign_keys fk
            INNER JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id = fk.object_id
            INNER JOIN sys.tables t    ON t.object_id = fk.parent_object_id
            INNER JOIN sys.schemas s   ON s.schema_id = t.schema_id
            INNER JOIN sys.columns c   ON c.object_id = fkc.parent_object_id AND c.column_id = fkc.parent_column_id
            INNER JOIN sys.tables rt   ON rt.object_id = fk.referenced_object_id
            INNER JOIN sys.schemas rs  ON rs.schema_id = rt.schema_id
            INNER JOIN sys.columns rc  ON rc.object_id = fkc.referenced_object_id AND rc.column_id = fkc.referenced_column_id
            WHERE t.is_ms_shipped = 0
            ORDER BY fk.name, fkc.constraint_column_id;
            """;

        return [.. await connection.QueryAsync<ForeignKeyRow>(new CommandDefinition(sql, cancellationToken: ct))];
    }

    private static async Task<List<IndexRow>> ReadIndexesAsync(SqlConnection connection, CancellationToken ct)
    {
        const string sql = """
            SELECT
                s.name  AS SchemaName,
                t.name  AS TableName,
                i.name  AS IndexName,
                c.name  AS ColumnName,
                CAST(ic.key_ordinal AS int) AS Ordinal,
                i.is_unique       AS IsUnique,
                i.is_primary_key  AS IsPrimaryKey,
                CAST(CASE WHEN i.type = 1 THEN 1 ELSE 0 END AS bit) AS IsClustered,
                CAST(ISNULL(ic.is_included_column, 0) AS bit)  AS IsIncluded,
                CAST(ISNULL(ic.is_descending_key, 0) AS bit)   AS IsDescending,
                CAST(ic.index_column_id AS int)                AS ColumnPosition,
                CAST(ISNULL(i.is_unique_constraint, 0) AS bit) AS IsUniqueConstraint,
                i.filter_definition AS FilterDefinition,
                i.type_desc         AS TypeDescription,
                i.has_filter        AS HasFilter,
                i.ignore_dup_key    AS IgnoreDuplicateKeys,
                i.is_disabled       AS IsDisabled
            FROM sys.indexes i
            INNER JOIN sys.tables t         ON t.object_id = i.object_id
            INNER JOIN sys.schemas s        ON s.schema_id = t.schema_id
            INNER JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
            INNER JOIN sys.columns c        ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            -- Hypothetical indexes are the tuning advisor's what-ifs, not real indexes.
            WHERE t.is_ms_shipped = 0 AND i.name IS NOT NULL AND i.is_hypothetical = 0
            ORDER BY s.name, t.name, i.name, ic.key_ordinal, ic.index_column_id;
            """;

        return [.. await connection.QueryAsync<IndexRow>(new CommandDefinition(sql, cancellationToken: ct))];
    }

    private static async Task<List<CheckRow>> ReadCheckConstraintsAsync(SqlConnection connection, CancellationToken ct)
    {
        const string sql = """
            SELECT
                s.name        AS SchemaName,
                t.name        AS TableName,
                ck.name       AS ConstraintName,
                ck.definition AS Definition,
                ck.is_not_for_replication AS NotForReplication,
                ck.is_disabled AS IsDisabled
            FROM sys.check_constraints ck
            INNER JOIN sys.tables t  ON t.object_id = ck.parent_object_id
            INNER JOIN sys.schemas s ON s.schema_id = t.schema_id
            WHERE t.is_ms_shipped = 0
            ORDER BY s.name, t.name, ck.name;
            """;

        return [.. await connection.QueryAsync<CheckRow>(new CommandDefinition(sql, cancellationToken: ct))];
    }

    // ---- assembly -------------------------------------------------------------------

    private static List<TableModel> BuildTables(
        List<ColumnRow> columnRows,
        List<KeyRow> keyRows,
        List<ForeignKeyRow> foreignKeyRows,
        List<IndexRow> indexRows,
        List<CheckRow> checkRows,
        List<TableOptionsRow> optionRows)
    {
        var primaryKeyColumns = keyRows
            .GroupBy(k => (k.SchemaName, k.TableName))
            .ToDictionary(g => g.Key, g => g.OrderBy(k => k.Ordinal).ToList());

        var foreignKeyColumnNames = foreignKeyRows
            .GroupBy(f => (f.SchemaName, f.TableName))
            .ToDictionary(
                g => g.Key,
                g => g.Select(f => f.ColumnName).ToHashSet(StringComparer.OrdinalIgnoreCase));

        // Columns first: every later structure references these instances.
        var columnsByTable = new Dictionary<(string, string), List<ColumnModel>>();

        foreach (var group in columnRows.GroupBy(c => (c.SchemaName, c.TableName)))
        {
            var key = group.Key;
            var keyNames = primaryKeyColumns.TryGetValue(key, out var pk)
                ? pk.Select(k => k.ColumnName).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : [];
            var fkNames = foreignKeyColumnNames.TryGetValue(key, out var fk) ? fk : [];

            columnsByTable[key] = [.. group
                .OrderBy(c => c.Ordinal)
                .Select(c => new ColumnModel
                {
                    Name = c.ColumnName,
                    Ordinal = c.Ordinal,
                    NativeType = c.NativeType,
                    DataType = MapType(c.NativeType),
                    Size = c.MaxLength,
                    Precision = c.Precision,
                    Scale = c.Scale,
                    AllowDbNull = c.IsNullable,
                    IsIdentity = c.IsIdentity,
                    IsComputed = c.IsComputed,
                    IsRowVersion = c.NativeType is "timestamp" or "rowversion",
                    IsPrimaryKeyMember = keyNames.Contains(c.ColumnName),
                    IsForeignKeyMember = fkNames.Contains(c.ColumnName),
                    DefaultValue = c.DefaultValue,
                    DefaultConstraintName = c.DefaultConstraintName,
                    IdentitySeed = c.IsIdentity ? c.IdentitySeed : null,
                    IdentityIncrement = c.IsIdentity ? c.IdentityIncrement : null,
                    IdentityNotForReplication = c.IdentityNotForReplication,
                    ComputedDefinition = c.ComputedDefinition,
                    IsPersisted = c.IsPersisted,
                    Collation = c.Collation,
                    UserTypeSchema = c.UserTypeSchema,
                    XmlCollectionSchema = c.XmlCollectionSchema,
                    XmlCollectionName = c.XmlCollectionName,
                    IsXmlDocument = c.IsXmlDocument,
                    IsSparse = c.IsSparse,
                    IsColumnSet = c.IsColumnSet,
                    IsRowGuidColumn = c.IsRowGuidColumn,
                    IsFileStream = c.IsFileStream,
                    MaskingFunction = c.MaskingFunction,
                    GeneratedAlways = (GeneratedAlwaysKind)c.GeneratedAlways,
                    IsHidden = c.IsHidden,
                    IsEncrypted = c.IsEncrypted,
                    IsGraphInternal = c.IsGraphInternal,
                    GraphPseudoColumn = c.GraphPseudoColumn,
                    TableName = c.TableName
                })];
        }

        var tables = new List<TableModel>();

        foreach (var (key, columns) in columnsByTable.OrderBy(k => k.Key.Item1).ThenBy(k => k.Key.Item2))
        {
            var (schemaName, tableName) = key;

            PrimaryKeyModel? primaryKey = null;

            if (primaryKeyColumns.TryGetValue(key, out var pkRows) && pkRows.Count > 0)
            {
                var members = pkRows
                    .Select(r => columns.FirstOrDefault(c =>
                        string.Equals(c.Name, r.ColumnName, StringComparison.OrdinalIgnoreCase)))
                    .Where(c => c is not null)
                    .Select(c => c!)
                    .ToList();

                if (members.Count > 0)
                {
                    primaryKey = new PrimaryKeyModel { Name = pkRows[0].ConstraintName, MemberColumns = members };
                }
            }

            var foreignKeys = foreignKeyRows
                .Where(f => f.SchemaName == schemaName && f.TableName == tableName)
                .GroupBy(f => f.ConstraintName)
                .Select(g =>
                {
                    var ordered = g.OrderBy(f => f.Ordinal).ToList();
                    var referencedTable = ordered[0].ReferencedTable;

                    return new ForeignKeyModel
                    {
                        Name = g.Key,
                        ForeignKeyTableName = tableName,
                        ForeignKeyMemberColumns = [.. ordered
                            .Select(f => columns.FirstOrDefault(c =>
                                string.Equals(c.Name, f.ColumnName, StringComparison.OrdinalIgnoreCase)))
                            .Where(c => c is not null)
                            .Select(c => c!)],
                        PrimaryKeyTableName = referencedTable,
                        PrimaryKeyTableOwner = ordered[0].ReferencedSchema,
                        DeleteAction = (ReferentialAction)ordered[0].DeleteAction,
                        UpdateAction = (ReferentialAction)ordered[0].UpdateAction,
                        NotForReplication = ordered[0].NotForReplication,
                        IsDisabled = ordered[0].IsDisabled,
                        PrimaryKeyMemberColumns = [.. ordered
                            .Select(f => ResolveReferencedColumn(columnsByTable, f))
                            .Where(c => c is not null)
                            .Select(c => c!)]
                    };
                })
                .Where(f => f.ForeignKeyMemberColumns.Count > 0)
                .ToList();

            var indexes = indexRows
                .Where(i => i.SchemaName == schemaName && i.TableName == tableName)
                .GroupBy(i => i.IndexName)
                .Select(g => new IndexModel
                {
                    Name = g.Key,
                    IsUnique = g.First().IsUnique,
                    IsPrimaryKey = g.First().IsPrimaryKey,
                    IsClustered = g.First().IsClustered,
                    IsUniqueConstraint = g.First().IsUniqueConstraint,
                    FilterDefinition = g.First().FilterDefinition,
                    TypeDescription = g.First().TypeDescription,
                    HasFilter = g.First().HasFilter,
                    IgnoreDuplicateKeys = g.First().IgnoreDuplicateKeys,
                    IsDisabled = g.First().IsDisabled,
                    MemberColumns = [.. g
                        .Where(i => !i.IsIncluded)
                        .OrderBy(i => i.Ordinal)
                        .Select(i => FindColumn(columns, i.ColumnName))
                        .OfType<ColumnModel>()],
                    IncludedColumns = [.. g
                        .Where(i => i.IsIncluded)
                        .OrderBy(i => i.ColumnPosition)
                        .Select(i => FindColumn(columns, i.ColumnName))
                        .OfType<ColumnModel>()],
                    DescendingColumns = [.. g
                        .Where(i => !i.IsIncluded && i.IsDescending)
                        .Select(i => i.ColumnName)]
                })
                .ToList();

            var checks = checkRows
                .Where(k => k.SchemaName == schemaName && k.TableName == tableName)
                .Select(k => new CheckConstraintModel
                {
                    Name = k.ConstraintName,
                    Definition = k.Definition,
                    NotForReplication = k.NotForReplication,
                    IsDisabled = k.IsDisabled
                })
                .ToList();

            var options = optionRows.FirstOrDefault(o => o.SchemaName == schemaName && o.TableName == tableName);

            tables.Add(new TableModel
            {
                Name = tableName,
                Owner = schemaName,
                Columns = columns,
                PrimaryKey = primaryKey,
                ForeignKeys = foreignKeys,
                Indexes = indexes,
                CheckConstraints = checks,
                Temporal = (TemporalKind)(options?.TemporalType ?? 0),
                TemporalPartner = options is { PartnerSchema: { } partnerSchema, PartnerTable: { } partnerTable }
                    ? (partnerSchema, partnerTable)
                    : null,
                SystemTimePeriod = options is { PeriodStart: { } start, PeriodEnd: { } end } ? (start, end) : null,
                HistoryRetention = options is { HistoryRetentionPeriod: { } count, HistoryRetentionUnit: { } unit }
                    ? (count, unit)
                    : null,
                Features = options is null ? TableFeatures.None : Features(options)
            });
        }

        return tables;
    }

    private static TableFeatures Features(TableOptionsRow options) =>
        (options.IsMemoryOptimized ? TableFeatures.MemoryOptimized : TableFeatures.None) |
        (options.IsNode ? TableFeatures.GraphNode : TableFeatures.None) |
        (options.IsEdge ? TableFeatures.GraphEdge : TableFeatures.None) |
        (options.IsLedger ? TableFeatures.Ledger : TableFeatures.None);

    private static ColumnModel? FindColumn(List<ColumnModel> columns, string name) =>
        columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    private static ColumnModel? ResolveReferencedColumn(
        Dictionary<(string, string), List<ColumnModel>> columnsByTable, ForeignKeyRow row) =>
        columnsByTable.TryGetValue((row.ReferencedSchema, row.ReferencedTable), out var referenced)
            ? referenced.FirstOrDefault(c => string.Equals(c.Name, row.ReferencedColumn, StringComparison.OrdinalIgnoreCase))
            : null;

    private static SqlDataType MapType(string nativeType) => nativeType.ToLowerInvariant() switch
    {
        "bigint" => SqlDataType.BigInt,
        "binary" => SqlDataType.Binary,
        "bit" => SqlDataType.Bit,
        "char" => SqlDataType.Char,
        "date" => SqlDataType.Date,
        "datetime" => SqlDataType.DateTime,
        "datetime2" => SqlDataType.DateTime2,
        "datetimeoffset" => SqlDataType.DateTimeOffset,
        "decimal" or "numeric" => SqlDataType.Decimal,
        "float" => SqlDataType.Float,
        "image" => SqlDataType.Image,
        "int" => SqlDataType.Int,
        "money" => SqlDataType.Money,
        "nchar" => SqlDataType.NChar,
        "ntext" => SqlDataType.NText,
        "nvarchar" or "sysname" => SqlDataType.NVarChar,
        "real" => SqlDataType.Real,
        "smalldatetime" => SqlDataType.SmallDateTime,
        "smallint" => SqlDataType.SmallInt,
        "smallmoney" => SqlDataType.SmallMoney,
        "sql_variant" => SqlDataType.Variant,
        "text" => SqlDataType.Text,
        "time" => SqlDataType.Time,
        "timestamp" or "rowversion" => SqlDataType.Timestamp,
        "tinyint" => SqlDataType.TinyInt,
        "uniqueidentifier" => SqlDataType.UniqueIdentifier,
        "varbinary" => SqlDataType.VarBinary,
        "varchar" => SqlDataType.VarChar,
        "xml" => SqlDataType.Xml,
        _ => SqlDataType.Unknown
    };
}
