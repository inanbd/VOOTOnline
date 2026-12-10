using Voot.CodeGen.Application.Models;
using Voot.CodeGen.Domain.Schema;
using Voot.CodeGen.Generation.Tests;

namespace Voot.CodeGen.Application.Tests;

public class CreateTableScriptBuilderTests
{
    private static ColumnModel Column(
        string name,
        string nativeType,
        int size = 0,
        int precision = 0,
        int scale = 0,
        bool nullable = false,
        bool identity = false,
        decimal? seed = null,
        decimal? increment = null,
        string? defaultValue = null,
        string? defaultName = null,
        string? computed = null,
        bool persisted = false,
        string? collation = null) => new()
        {
            Name = name,
            Ordinal = 0,
            NativeType = nativeType,
            DataType = SqlDataType.Unknown,
            Size = size,
            Precision = precision,
            Scale = scale,
            AllowDbNull = nullable,
            IsIdentity = identity,
            IdentitySeed = seed,
            IdentityIncrement = increment,
            DefaultValue = defaultValue,
            DefaultConstraintName = defaultName,
            IsComputed = computed is not null,
            ComputedDefinition = computed,
            IsPersisted = persisted,
            Collation = collation,
            TableName = "T"
        };

    /// <summary>An invoice table exercising every clause the builder writes.</summary>
    private static TableModel Invoice()
    {
        var id = Column("InvoiceId", "int", identity: true, seed: 1000, increment: 1);
        var customer = Column("CustomerId", "int");
        var code = Column("Code", "varchar", size: 20, collation: "Latin1_General_CS_AS");
        var qty = Column("Qty", "int", defaultValue: "((1))", defaultName: "DF_Invoice_Qty");
        var price = Column("Price", "decimal", precision: 18, scale: 2);
        var total = Column("Total", "decimal", nullable: true, computed: "([Qty]*[Price])", persisted: true);
        var issued = Column("IssuedAt", "datetime2", precision: 27, scale: 3, defaultValue: "(sysutcdatetime())", defaultName: "DF_Invoice_Issued");
        var note = Column("Note", "nvarchar", size: -1, nullable: true);

        return new TableModel
        {
            Name = "tbl_Invoice",
            Owner = "sales",
            Columns = [id, customer, code, qty, price, total, issued, note],
            PrimaryKey = new PrimaryKeyModel { Name = "PK_Invoice", MemberColumns = [id] },
            ForeignKeys =
            [
                new ForeignKeyModel
                {
                    Name = "FK_Invoice_Customer",
                    ForeignKeyTableName = "tbl_Invoice",
                    ForeignKeyMemberColumns = [customer],
                    PrimaryKeyTableName = "tbl_Customer",
                    PrimaryKeyTableOwner = "dbo",
                    PrimaryKeyMemberColumns = [Column("CustomerId", "int")],
                    DeleteAction = ReferentialAction.Cascade
                }
            ],
            Indexes =
            [
                new IndexModel
                {
                    Name = "PK_Invoice", MemberColumns = [id], IsPrimaryKey = true, IsUnique = true,
                    IsClustered = true, TypeDescription = "CLUSTERED"
                },
                new IndexModel
                {
                    Name = "UQ_Invoice_Code", MemberColumns = [code], IsUnique = true, IsUniqueConstraint = true,
                    TypeDescription = "NONCLUSTERED"
                },
                new IndexModel
                {
                    Name = "IX_Invoice_Customer", MemberColumns = [customer, issued], DescendingColumns = ["IssuedAt"],
                    IncludedColumns = [total], FilterDefinition = "([Note] IS NOT NULL)", TypeDescription = "NONCLUSTERED"
                },
                new IndexModel
                {
                    Name = "CCI_Invoice", MemberColumns = [], IncludedColumns = [qty, price],
                    TypeDescription = "NONCLUSTERED COLUMNSTORE"
                },
                new IndexModel
                {
                    Name = "XML_Invoice", MemberColumns = [], TypeDescription = "XML"
                }
            ],
            CheckConstraints = [new CheckConstraintModel { Name = "CK_Invoice_Qty", Definition = "([Qty]>(0))" }]
        };
    }

    [Fact]
    public void Declares_every_column_as_the_catalog_describes_it()
    {
        var sql = CreateTableScriptBuilder.Build(Invoice());

        Assert.Contains("CREATE TABLE [sales].[tbl_Invoice]", sql, StringComparison.Ordinal);
        Assert.Contains("[InvoiceId] int IDENTITY(1000,1) NOT NULL,", sql, StringComparison.Ordinal);
        Assert.Contains("[Code] varchar(20) COLLATE Latin1_General_CS_AS NOT NULL,", sql, StringComparison.Ordinal);
        Assert.Contains("[Qty] int NOT NULL CONSTRAINT [DF_Invoice_Qty] DEFAULT ((1)),", sql, StringComparison.Ordinal);
        Assert.Contains("[Price] decimal(18, 2) NOT NULL,", sql, StringComparison.Ordinal);
        Assert.Contains("[Note] nvarchar(max) NULL,", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Keeps_the_fractional_seconds_of_datetime2()
    {
        var sql = CreateTableScriptBuilder.Build(Invoice());

        Assert.Contains("[IssuedAt] datetime2(3) NOT NULL CONSTRAINT [DF_Invoice_Issued] DEFAULT (sysutcdatetime())", sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("datetime2", 0, 7, "datetime2(7)")]
    [InlineData("datetimeoffset", 0, 0, "datetimeoffset(0)")]
    [InlineData("time", 0, 3, "time(3)")]
    [InlineData("float", 53, 0, "float")]
    [InlineData("float", 24, 0, "float(24)")]
    [InlineData("decimal", 10, 4, "decimal(10, 4)")]
    [InlineData("geography", 0, 0, "geography")]
    public void Declares_types_exactly(string native, int precision, int scale, string expected) =>
        Assert.Equal(expected, CreateTableScriptBuilder.DeclaredType(Column("C", native, precision: precision, scale: scale)));

    [Fact]
    public void Writes_a_computed_column_as_its_expression()
    {
        var sql = CreateTableScriptBuilder.Build(Invoice());

        Assert.Contains("[Total] AS ([Qty]*[Price]) PERSISTED,", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("[Total] decimal", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Declares_a_persisted_computed_column_not_null_only_when_it_is()
    {
        var notNull = CreateTableScriptBuilder.ColumnDefinition(
            Column("Total", "int", computed: "([A]+[B])", persisted: true));
        var virtualColumn = CreateTableScriptBuilder.ColumnDefinition(
            Column("Total", "int", computed: "([A]+[B])"));

        Assert.Equal("[Total] AS ([A]+[B]) PERSISTED NOT NULL", notNull);
        Assert.Equal("[Total] AS ([A]+[B])", virtualColumn);
    }

    [Fact]
    public void Puts_keys_unique_and_check_constraints_inside_the_table()
    {
        var sql = CreateTableScriptBuilder.Build(Invoice());

        Assert.Contains("CONSTRAINT [PK_Invoice] PRIMARY KEY CLUSTERED ([InvoiceId] ASC),", sql, StringComparison.Ordinal);
        Assert.Contains("CONSTRAINT [UQ_Invoice_Code] UNIQUE NONCLUSTERED ([Code] ASC),", sql, StringComparison.Ordinal);
        Assert.Contains("CONSTRAINT [CK_Invoice_Qty] CHECK ([Qty]>(0))\n);", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Adds_foreign_keys_after_the_table_with_their_actions()
    {
        var sql = CreateTableScriptBuilder.Build(Invoice());

        var create = sql.IndexOf("CREATE TABLE", StringComparison.Ordinal);
        var foreignKey = sql.IndexOf("ADD CONSTRAINT [FK_Invoice_Customer]", StringComparison.Ordinal);

        Assert.True(foreignKey > create, "foreign keys follow the table so it can be created first");
        Assert.Contains("FOREIGN KEY ([CustomerId])", sql, StringComparison.Ordinal);
        Assert.Contains("REFERENCES [dbo].[tbl_Customer] ([CustomerId])", sql, StringComparison.Ordinal);
        Assert.Contains("ON DELETE CASCADE", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ON UPDATE", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Creates_other_indexes_with_their_order_includes_and_filter()
    {
        var sql = CreateTableScriptBuilder.Build(Invoice());

        Assert.Contains(
            "CREATE NONCLUSTERED INDEX [IX_Invoice_Customer] ON [sales].[tbl_Invoice] ([CustomerId] ASC, [IssuedAt] DESC) " +
            "INCLUDE ([Total]) WHERE ([Note] IS NOT NULL);",
            sql,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Does_not_repeat_the_key_or_unique_constraint_as_an_index()
    {
        var sql = CreateTableScriptBuilder.Build(Invoice());

        Assert.DoesNotContain("INDEX [PK_Invoice]", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("INDEX [UQ_Invoice_Code]", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Scripts_columnstore_indexes_with_their_own_syntax()
    {
        var sql = CreateTableScriptBuilder.Build(Invoice());

        Assert.Contains(
            "CREATE NONCLUSTERED COLUMNSTORE INDEX [CCI_Invoice] ON [sales].[tbl_Invoice] ([Qty], [Price]);\nGO",
            sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Scripts_a_clustered_columnstore_index_without_columns()
    {
        var table = Invoice();
        var heap = new TableModel
        {
            Name = table.Name,
            Owner = table.Owner,
            Columns = table.Columns,
            ForeignKeys = [],
            Indexes = [new IndexModel { Name = "CCI_All", MemberColumns = [], TypeDescription = "CLUSTERED COLUMNSTORE" }]
        };

        var sql = CreateTableScriptBuilder.Build(heap);

        Assert.Contains("CREATE CLUSTERED COLUMNSTORE INDEX [CCI_All] ON [sales].[tbl_Invoice];\nGO", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Leaves_other_index_types_with_their_own_syntax_as_a_note()
    {
        var sql = CreateTableScriptBuilder.Build(Invoice());

        Assert.Contains("-- Index [XML_Invoice] (xml) is not scripted here.", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("INDEX [XML_Invoice]", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Escapes_closing_brackets_in_names()
    {
        var odd = Column("Weird]Name", "int");
        var table = new TableModel
        {
            Name = "My]Table",
            Owner = "dbo",
            Columns = [odd],
            PrimaryKey = new PrimaryKeyModel { Name = "PK]x", MemberColumns = [odd] },
            ForeignKeys = []
        };

        var sql = CreateTableScriptBuilder.Build(table);

        Assert.Contains("CREATE TABLE [dbo].[My]]Table]", sql, StringComparison.Ordinal);
        Assert.Contains("[Weird]]Name] int NOT NULL", sql, StringComparison.Ordinal);
        Assert.Contains("CONSTRAINT [PK]]x] PRIMARY KEY ([Weird]]Name] ASC)", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Leaves_clustering_to_the_server_when_the_key_index_is_unknown()
    {
        // A model built without indexes, e.g. from a saved snapshot.
        var sql = CreateTableScriptBuilder.Build(TestSchema.Build().FindTable("tbl_Country")!);

        Assert.Contains("CONSTRAINT [PK_Country] PRIMARY KEY ([CountryId] ASC)", sql, StringComparison.Ordinal);
        Assert.Contains("[CountryId] int IDENTITY NOT NULL", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Wraps_an_expression_only_when_it_is_not_already_wrapped()
    {
        Assert.Equal("[A] int NOT NULL DEFAULT (0)", CreateTableScriptBuilder.ColumnDefinition(Column("A", "int", defaultValue: "0")));
        Assert.Equal("[A] int NOT NULL DEFAULT ((1) + (2))", CreateTableScriptBuilder.ColumnDefinition(Column("A", "int", defaultValue: "(1) + (2)")));
        Assert.Equal("[A] int NOT NULL DEFAULT ((0))", CreateTableScriptBuilder.ColumnDefinition(Column("A", "int", defaultValue: "((0))")));
    }

    [Fact]
    public void Scripts_a_table_without_a_primary_key()
    {
        var sql = CreateTableScriptBuilder.Build(TestSchema.Build().FindTable("tbl_AuditLog")!);

        Assert.Contains("CREATE TABLE [dbo].[tbl_AuditLog]\n(\n    [Message] nvarchar(max) NOT NULL\n);", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIMARY KEY", sql, StringComparison.Ordinal);
    }
}
