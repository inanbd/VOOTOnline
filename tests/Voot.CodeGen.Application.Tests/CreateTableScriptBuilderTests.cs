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
        string? seed = null,
        string? increment = null,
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
        var id = Column("InvoiceId", "int", identity: true, seed: "1000", increment: "1");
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
    public void Keeps_a_name_with_a_line_break_inside_the_header_comment()
    {
        var id = Column("Id", "int");
        var table = new TableModel
        {
            Name = "T\nDROP TABLE x --",
            Owner = "dbo",
            Columns = [id],
            PrimaryKey = new PrimaryKeyModel { Name = "PK_T", MemberColumns = [id] },
            ForeignKeys = []
        };

        var sql = CreateTableScriptBuilder.Build(table);

        Assert.Contains("-- CREATE TABLE for [dbo].[T DROP TABLE x --]\n", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE [dbo].[T\nDROP TABLE x --]", sql, StringComparison.Ordinal);
    }

    private static TableModel Single(ColumnModel[] columns, Func<TableModel, TableModel>? change = null)
    {
        var table = new TableModel
        {
            Name = "T",
            Owner = "dbo",
            Columns = columns,
            PrimaryKey = new PrimaryKeyModel { Name = "PK_T", MemberColumns = [columns[0]] },
            ForeignKeys = []
        };

        return change is null ? table : change(table);
    }

    [Fact]
    public void Lists_definitions_the_login_cannot_see_instead_of_failing()
    {
        var id = Column("Id", "int");
        var hiddenDefault = Column("Qty", "int", defaultName: "DF_T_Qty");
        var hiddenComputed = new ColumnModel
        {
            Name = "Total", Ordinal = 2, NativeType = "int", DataType = SqlDataType.Int, IsComputed = true, TableName = "T"
        };
        var table = new TableModel
        {
            Name = "T",
            Owner = "dbo",
            Columns = [id, hiddenDefault, hiddenComputed],
            PrimaryKey = new PrimaryKeyModel { Name = "PK_T", MemberColumns = [id] },
            ForeignKeys = [],
            CheckConstraints = [new CheckConstraintModel { Name = "CK_T_Qty", Definition = null }],
            Indexes = [new IndexModel { Name = "UX_T_Qty", MemberColumns = [hiddenDefault], IsUnique = true, HasFilter = true }]
        };

        var sql = CreateTableScriptBuilder.Build(table);

        Assert.Contains("may not see some definitions (it needs VIEW DEFINITION)", sql, StringComparison.Ordinal);
        Assert.Contains("--   computed column [Total] (left out)", sql, StringComparison.Ordinal);
        Assert.Contains("--   default [DF_T_Qty] on [Qty] (left out)", sql, StringComparison.Ordinal);
        Assert.Contains("--   check constraint [CK_T_Qty] (left out)", sql, StringComparison.Ordinal);
        Assert.Contains("-- Index [UX_T_Qty] is filtered, and this login may not see its filter", sql, StringComparison.Ordinal);
        Assert.Contains("[Qty] int NOT NULL,", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("[Total]", sql.Split("CREATE TABLE")[2], StringComparison.Ordinal);
        Assert.DoesNotContain("CREATE UNIQUE", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Writes_identity_seeds_beyond_the_decimal_range_verbatim()
    {
        var id = Column("Id", "numeric", precision: 38, identity: true,
            seed: "100000000000000000000000000000", increment: "-5");

        var sql = CreateTableScriptBuilder.ColumnDefinition(id);

        Assert.Equal("[Id] numeric(38, 0) IDENTITY(100000000000000000000000000000,-5) NOT NULL", sql);
    }

    [Fact]
    public void Qualifies_user_defined_and_typed_xml_columns()
    {
        var alias = new ColumnModel
        {
            Name = "Code", Ordinal = 0, NativeType = "Wide Name", UserTypeSchema = "app", DataType = SqlDataType.Unknown,
            Size = 40, AllowDbNull = true, TableName = "T"
        };
        var document = new ColumnModel
        {
            Name = "Doc", Ordinal = 1, NativeType = "xml", DataType = SqlDataType.Xml, Size = -1, AllowDbNull = true,
            XmlCollectionSchema = "dbo", XmlCollectionName = "OrderXsd", IsXmlDocument = true, TableName = "T"
        };
        var content = new ColumnModel
        {
            Name = "Frag", Ordinal = 2, NativeType = "xml", DataType = SqlDataType.Xml, Size = -1, AllowDbNull = true,
            XmlCollectionSchema = "dbo", XmlCollectionName = "OrderXsd", TableName = "T"
        };

        Assert.Equal("[Code] [app].[Wide Name] NULL", CreateTableScriptBuilder.ColumnDefinition(alias));
        Assert.Equal("[Doc] xml(DOCUMENT [dbo].[OrderXsd]) NULL", CreateTableScriptBuilder.ColumnDefinition(document));
        Assert.Equal("[Frag] xml(CONTENT [dbo].[OrderXsd]) NULL", CreateTableScriptBuilder.ColumnDefinition(content));
    }

    [Fact]
    public void Writes_column_attributes_that_change_behaviour()
    {
        var sparse = new ColumnModel
        {
            Name = "S", Ordinal = 0, NativeType = "varchar", DataType = SqlDataType.VarChar, Size = 10,
            AllowDbNull = true, IsSparse = true, TableName = "T"
        };
        var set = new ColumnModel
        {
            Name = "Props", Ordinal = 1, NativeType = "xml", DataType = SqlDataType.Xml, Size = -1,
            AllowDbNull = true, IsColumnSet = true, TableName = "T"
        };
        var rowGuid = new ColumnModel
        {
            Name = "G", Ordinal = 2, NativeType = "uniqueidentifier", DataType = SqlDataType.UniqueIdentifier,
            IsRowGuidColumn = true, DefaultValue = "(newsequentialid())", DefaultConstraintName = "DF_G", TableName = "T"
        };
        var masked = new ColumnModel
        {
            Name = "Phone", Ordinal = 3, NativeType = "varchar", DataType = SqlDataType.VarChar, Size = 20,
            AllowDbNull = true, MaskingFunction = "partial(2, \"XX''X\", 0)", TableName = "T"
        };
        var start = new ColumnModel
        {
            Name = "ValidFrom", Ordinal = 4, NativeType = "datetime2", DataType = SqlDataType.DateTime2, Scale = 2,
            GeneratedAlways = GeneratedAlwaysKind.RowStart, IsHidden = true, TableName = "T"
        };
        var identity = Column("Id", "int", identity: true, seed: "1", increment: "1") is var plain
            ? new ColumnModel
            {
                Name = plain.Name, Ordinal = plain.Ordinal, NativeType = plain.NativeType, DataType = plain.DataType,
                IsIdentity = true, IdentitySeed = "1", IdentityIncrement = "1", IdentityNotForReplication = true, TableName = "T"
            }
            : null;

        Assert.Equal("[S] varchar(10) SPARSE NULL", CreateTableScriptBuilder.ColumnDefinition(sparse));
        Assert.Equal("[Props] xml COLUMN_SET FOR ALL_SPARSE_COLUMNS", CreateTableScriptBuilder.ColumnDefinition(set));
        Assert.Equal(
            "[G] uniqueidentifier NOT NULL ROWGUIDCOL CONSTRAINT [DF_G] DEFAULT (newsequentialid())",
            CreateTableScriptBuilder.ColumnDefinition(rowGuid));
        Assert.Equal(
            "[Phone] varchar(20) MASKED WITH (FUNCTION = 'partial(2, \"XX''X\", 0)') NULL",
            CreateTableScriptBuilder.ColumnDefinition(masked));
        Assert.Equal(
            "[ValidFrom] datetime2(2) GENERATED ALWAYS AS ROW START HIDDEN NOT NULL",
            CreateTableScriptBuilder.ColumnDefinition(start));
        Assert.Equal("[Id] int IDENTITY(1,1) NOT FOR REPLICATION NOT NULL", CreateTableScriptBuilder.ColumnDefinition(identity!));
    }

    [Fact]
    public void Declares_system_versioning_and_its_period()
    {
        var id = Column("Id", "int");
        var from = new ColumnModel
        {
            Name = "ValidFrom", Ordinal = 1, NativeType = "datetime2", DataType = SqlDataType.DateTime2, Scale = 7,
            GeneratedAlways = GeneratedAlwaysKind.RowStart, TableName = "T"
        };
        var to = new ColumnModel
        {
            Name = "ValidTo", Ordinal = 2, NativeType = "datetime2", DataType = SqlDataType.DateTime2, Scale = 7,
            GeneratedAlways = GeneratedAlwaysKind.RowEnd, TableName = "T"
        };

        var sql = CreateTableScriptBuilder.Build(Single([id, from, to], t => new TableModel
        {
            Name = t.Name, Owner = t.Owner, Columns = t.Columns, PrimaryKey = t.PrimaryKey, ForeignKeys = [],
            Temporal = TemporalKind.SystemVersioned,
            TemporalPartner = ("history", "T_History"),
            SystemTimePeriod = ("ValidFrom", "ValidTo")
        }));

        Assert.Contains("    PERIOD FOR SYSTEM_TIME ([ValidFrom], [ValidTo])\n)\n", sql, StringComparison.Ordinal);
        Assert.Contains("WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = [history].[T_History]));\nGO", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Explains_a_history_table()
    {
        var sql = CreateTableScriptBuilder.Build(Single([Column("Id", "int")], t => new TableModel
        {
            Name = t.Name, Owner = t.Owner, Columns = t.Columns, ForeignKeys = [],
            Temporal = TemporalKind.History,
            TemporalPartner = ("dbo", "Orders")
        }));

        Assert.Contains("-- Note: this is the history table of [dbo].[Orders].", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("SYSTEM_VERSIONING", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Scripts_indexes_before_foreign_keys_that_may_reference_them()
    {
        var id = Column("Id", "int");
        var code = Column("Code", "int");
        var parent = Column("ParentCode", "int", nullable: true);
        var sql = CreateTableScriptBuilder.Build(new TableModel
        {
            Name = "SelfUq",
            Owner = "dbo",
            Columns = [id, code, parent],
            PrimaryKey = new PrimaryKeyModel { Name = "PK_SelfUq", MemberColumns = [id] },
            ForeignKeys =
            [
                new ForeignKeyModel
                {
                    Name = "FK_SelfUq_Parent", ForeignKeyTableName = "SelfUq", ForeignKeyMemberColumns = [parent],
                    PrimaryKeyTableName = "SelfUq", PrimaryKeyTableOwner = "dbo", PrimaryKeyMemberColumns = [code],
                    NotForReplication = true, IsDisabled = true
                }
            ],
            Indexes =
            [
                new IndexModel { Name = "IX_SelfUq_Parent", MemberColumns = [parent], IsDisabled = true },
                new IndexModel { Name = "UX_SelfUq_Code", MemberColumns = [code], IsUnique = true, IgnoreDuplicateKeys = true },
                new IndexModel { Name = "CX_SelfUq", MemberColumns = [code], IsClustered = true }
            ]
        });

        var clustered = sql.IndexOf("CREATE CLUSTERED INDEX [CX_SelfUq]", StringComparison.Ordinal);
        var unique = sql.IndexOf("CREATE UNIQUE NONCLUSTERED INDEX [UX_SelfUq_Code] ON [dbo].[SelfUq] ([Code] ASC) WITH (IGNORE_DUP_KEY = ON);", StringComparison.Ordinal);
        var foreignKey = sql.IndexOf("ADD CONSTRAINT [FK_SelfUq_Parent]", StringComparison.Ordinal);

        Assert.True(clustered > 0 && unique > clustered && foreignKey > unique, sql);
        Assert.Contains("    NOT FOR REPLICATION;\nGO\nALTER TABLE [dbo].[SelfUq] NOCHECK CONSTRAINT [FK_SelfUq_Parent];", sql, StringComparison.Ordinal);
        Assert.EndsWith("ALTER INDEX [IX_SelfUq_Parent] ON [dbo].[SelfUq] DISABLE;\nGO\n", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Writes_check_constraint_options()
    {
        var sql = CreateTableScriptBuilder.Build(Single([Column("Qty", "int")], t => new TableModel
        {
            Name = t.Name, Owner = t.Owner, Columns = t.Columns, PrimaryKey = t.PrimaryKey, ForeignKeys = [],
            CheckConstraints = [new CheckConstraintModel { Name = "CK_Qty", Definition = "([Qty]>(0))", NotForReplication = true, IsDisabled = true }]
        }));

        Assert.Contains("CONSTRAINT [CK_Qty] CHECK NOT FOR REPLICATION ([Qty]>(0))", sql, StringComparison.Ordinal);
        Assert.Contains("ALTER TABLE [dbo].[T] NOCHECK CONSTRAINT [CK_Qty];", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Scripts_a_graph_node_without_its_internal_columns()
    {
        var nodeId = new ColumnModel
        {
            Name = "$node_id_ABC", Ordinal = 0, NativeType = "nvarchar", DataType = SqlDataType.NVarChar, Size = 1000,
            IsGraphInternal = true, IsComputed = true, TableName = "T"
        };
        var id = Column("Id", "int");
        var sql = CreateTableScriptBuilder.Build(new TableModel
        {
            Name = "Person", Owner = "dbo", Columns = [nodeId, id], ForeignKeys = [], Features = TableFeatures.GraphNode,
            Indexes = [new IndexModel { Name = "GRAPH_UNIQUE_INDEX_ABC", MemberColumns = [nodeId], IsUnique = true }]
        });

        Assert.DoesNotContain("node_id", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("GRAPH_UNIQUE_INDEX", sql, StringComparison.Ordinal);
        Assert.Contains("    [Id] int NOT NULL\n) AS NODE;\nGO", sql, StringComparison.Ordinal);
    }

    private static ColumnModel Graph(string name, string? pseudo, bool computed = false) => new()
    {
        Name = name, Ordinal = 0, NativeType = "bigint", DataType = SqlDataType.BigInt,
        IsGraphInternal = true, GraphPseudoColumn = pseudo, IsComputed = computed, TableName = "T"
    };

    [Fact]
    public void Scripts_an_edge_table_without_columns_of_its_own()
    {
        var sql = CreateTableScriptBuilder.Build(new TableModel
        {
            Name = "FriendOf", Owner = "dbo", ForeignKeys = [], Features = TableFeatures.GraphEdge,
            Columns =
            [
                Graph("graph_id_1", "$edge_id"), Graph("$edge_id_1", "$edge_id", computed: true),
                Graph("from_obj_id_1", "$from_id"), Graph("from_id_1", "$from_id"), Graph("$from_id_1", "$from_id", computed: true),
                Graph("to_obj_id_1", "$to_id"), Graph("to_id_1", "$to_id"), Graph("$to_id_1", "$to_id", computed: true)
            ]
        });

        Assert.Contains("\nCREATE TABLE [dbo].[FriendOf] AS EDGE;\nGO\n", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("(", sql.Split("CREATE TABLE [dbo]")[1], StringComparison.Ordinal);
    }

    [Fact]
    public void Names_graph_columns_in_keys_and_indexes_by_their_pseudo_columns()
    {
        var fromObject = Graph("from_obj_id_1", "$from_id");
        var from = Graph("from_id_1", "$from_id");
        var toObject = Graph("to_obj_id_1", "$to_id");
        var to = Graph("to_id_1", "$to_id");
        var weight = Column("W", "int", nullable: true);
        var sql = CreateTableScriptBuilder.Build(new TableModel
        {
            Name = "E", Owner = "dbo", ForeignKeys = [], Features = TableFeatures.GraphEdge,
            Columns = [Graph("graph_id_1", "$edge_id"), fromObject, from, toObject, to, weight],
            Indexes =
            [
                new IndexModel
                {
                    Name = "UQ_E", MemberColumns = [fromObject, from, toObject, to], IsUnique = true, IsUniqueConstraint = true,
                    DescendingColumns = ["to_obj_id_1", "to_id_1"]
                },
                new IndexModel { Name = "IX_E", MemberColumns = [toObject, to, weight], IncludedColumns = [fromObject, from] }
            ]
        });

        Assert.Contains("CONSTRAINT [UQ_E] UNIQUE NONCLUSTERED ($from_id ASC, $to_id DESC)", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE NONCLUSTERED INDEX [IX_E] ON [dbo].[E] ($to_id ASC, [W] ASC) INCLUDE ($from_id);", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("obj_id", sql, StringComparison.Ordinal);

        var node = Graph("graph_id_2", "$node_id");
        var name = Column("Name", "int");
        var nodeSql = CreateTableScriptBuilder.Build(new TableModel
        {
            Name = "N", Owner = "dbo", ForeignKeys = [], Features = TableFeatures.GraphNode, Columns = [node, name],
            PrimaryKey = new PrimaryKeyModel { Name = "PK_N", MemberColumns = [node] },
            Indexes = [new IndexModel { Name = "PK_N", MemberColumns = [node], IsPrimaryKey = true, IsUnique = true }]
        });

        Assert.Contains("CONSTRAINT [PK_N] PRIMARY KEY NONCLUSTERED ($node_id ASC)\n) AS NODE;", nodeSql, StringComparison.Ordinal);
    }

    [Fact]
    public void Leaves_out_what_uses_a_column_the_script_leaves_out()
    {
        var id = Column("Id", "int");
        var a = Column("A", "int");
        var hiddenKeyPart = new ColumnModel
        {
            Name = "B", Ordinal = 2, NativeType = "int", DataType = SqlDataType.Int, IsComputed = true, IsPersisted = true, TableName = "T"
        };
        var hiddenIndexed = new ColumnModel
        {
            Name = "C", Ordinal = 3, NativeType = "int", DataType = SqlDataType.Int, IsComputed = true, AllowDbNull = true, TableName = "T"
        };
        var ledger = new ColumnModel
        {
            Name = "ledger_start_transaction_id", Ordinal = 4, NativeType = "bigint", DataType = SqlDataType.BigInt,
            GeneratedAlways = GeneratedAlwaysKind.TransactionIdStart, TableName = "T"
        };
        var parent = Column("ParentB", "int", nullable: true);

        var sql = CreateTableScriptBuilder.Build(new TableModel
        {
            Name = "Calc", Owner = "dbo", Features = TableFeatures.Ledger,
            Columns = [id, a, hiddenKeyPart, hiddenIndexed, ledger, parent],
            PrimaryKey = new PrimaryKeyModel { Name = "PK_Calc", MemberColumns = [id, hiddenKeyPart] },
            Indexes =
            [
                new IndexModel { Name = "PK_Calc", MemberColumns = [id, hiddenKeyPart], IsPrimaryKey = true, IsUnique = true, IsClustered = true },
                new IndexModel { Name = "UQ_Calc_A", MemberColumns = [a], IsUnique = true, IsUniqueConstraint = true },
                new IndexModel { Name = "IX_Calc_C", MemberColumns = [hiddenIndexed], IncludedColumns = [a] },
                new IndexModel { Name = "IX_Calc_A", MemberColumns = [a], IncludedColumns = [hiddenIndexed] },
                new IndexModel { Name = "IX_Calc_Ledger", MemberColumns = [ledger], IsDisabled = true },
                new IndexModel { Name = "IX_Calc_Id", MemberColumns = [id] }
            ],
            ForeignKeys =
            [
                new ForeignKeyModel
                {
                    Name = "FK_Calc_Self", ForeignKeyTableName = "Calc", ForeignKeyMemberColumns = [parent, parent],
                    PrimaryKeyTableName = "Calc", PrimaryKeyTableOwner = "dbo", PrimaryKeyMemberColumns = [id, hiddenKeyPart]
                },
                new ForeignKeyModel
                {
                    Name = "FK_Calc_B", ForeignKeyTableName = "Calc", ForeignKeyMemberColumns = [hiddenKeyPart],
                    PrimaryKeyTableName = "Other", PrimaryKeyTableOwner = "dbo", PrimaryKeyMemberColumns = [Column("B", "int")]
                },
                new ForeignKeyModel
                {
                    Name = "FK_Calc_A", ForeignKeyTableName = "Calc", ForeignKeyMemberColumns = [a],
                    PrimaryKeyTableName = "Other", PrimaryKeyTableOwner = "dbo", PrimaryKeyMemberColumns = [Column("A", "int")]
                }
            ]
        });

        Assert.Contains("-- These use a column this script leaves out, so they are not scripted either:\n", sql, StringComparison.Ordinal);

        foreach (var item in new[] { "primary key [PK_Calc]", "index [IX_Calc_C]", "index [IX_Calc_A]", "index [IX_Calc_Ledger]", "foreign key [FK_Calc_Self]", "foreign key [FK_Calc_B]" })
        {
            Assert.Contains("--   " + item + "\n", sql, StringComparison.Ordinal);
        }

        var body = sql[sql.IndexOf("SET ANSI_NULLS", StringComparison.Ordinal)..];
        Assert.DoesNotContain("PRIMARY KEY", body, StringComparison.Ordinal);
        Assert.DoesNotContain("[B]", body, StringComparison.Ordinal);
        Assert.DoesNotContain("[C]", body, StringComparison.Ordinal);
        Assert.DoesNotContain("ledger", body, StringComparison.Ordinal);
        Assert.DoesNotContain("DISABLE", body, StringComparison.Ordinal);
        Assert.Contains("CONSTRAINT [UQ_Calc_A] UNIQUE NONCLUSTERED ([A] ASC)", body, StringComparison.Ordinal);
        Assert.Contains("CREATE NONCLUSTERED INDEX [IX_Calc_Id]", body, StringComparison.Ordinal);
        Assert.Contains("ADD CONSTRAINT [FK_Calc_A]", body, StringComparison.Ordinal);
    }

    [Fact]
    public void Disables_only_indexes_the_script_creates_including_keys()
    {
        var id = Column("Id", "int");
        var code = Column("Code", "int");
        var document = Column("Doc", "xml", nullable: true);
        var sql = CreateTableScriptBuilder.Build(new TableModel
        {
            Name = "Dis", Owner = "dbo", Columns = [id, code, document],
            PrimaryKey = new PrimaryKeyModel { Name = "PK_Dis", MemberColumns = [id] },
            Indexes =
            [
                new IndexModel { Name = "PK_Dis", MemberColumns = [id], IsPrimaryKey = true, IsUnique = true, IsClustered = true, IsDisabled = true },
                new IndexModel { Name = "UQ_Dis", MemberColumns = [code], IsUnique = true, IsUniqueConstraint = true, IsDisabled = true },
                new IndexModel { Name = "PXML_Dis", MemberColumns = [document], TypeDescription = "XML", IsDisabled = true },
                new IndexModel { Name = "SIX_Dis", MemberColumns = [document], TypeDescription = "SPATIAL", IsDisabled = true },
                new IndexModel { Name = "IX_Dis", MemberColumns = [code], IsDisabled = true }
            ],
            ForeignKeys =
            [
                new ForeignKeyModel
                {
                    Name = "FK_Dis", ForeignKeyTableName = "Dis", ForeignKeyMemberColumns = [code],
                    PrimaryKeyTableName = "Other", PrimaryKeyTableOwner = "dbo", PrimaryKeyMemberColumns = [Column("Id", "int")]
                }
            ]
        });

        Assert.DoesNotContain("ALTER INDEX [PXML_Dis]", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ALTER INDEX [SIX_Dis]", sql, StringComparison.Ordinal);

        var foreignKey = sql.IndexOf("ADD CONSTRAINT [FK_Dis]", StringComparison.Ordinal);
        var index = sql.IndexOf("ALTER INDEX [IX_Dis] ON [dbo].[Dis] DISABLE;", StringComparison.Ordinal);
        var unique = sql.IndexOf("ALTER INDEX [UQ_Dis] ON [dbo].[Dis] DISABLE;", StringComparison.Ordinal);
        var key = sql.IndexOf("ALTER INDEX [PK_Dis] ON [dbo].[Dis] DISABLE;", StringComparison.Ordinal);

        Assert.True(foreignKey > 0 && index > foreignKey && unique > foreignKey && key > index && key > unique, sql);
        Assert.Contains("-- Note: [PK_Dis] is disabled in the database, so the script disables it last.", sql, StringComparison.Ordinal);
        Assert.Contains("-- Note: [UQ_Dis] is disabled", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("-- Note: [IX_Dis]", sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(6, "MONTH", ", HISTORY_RETENTION_PERIOD = 6 MONTHS))")]
    [InlineData(1, "YEAR", ", HISTORY_RETENTION_PERIOD = 1 YEAR))")]
    [InlineData(3, "fortnight", "HISTORY_TABLE = [history].[T_History]))")]
    public void Keeps_the_history_retention_period(int count, string unit, string expected)
    {
        var sql = CreateTableScriptBuilder.Build(Single([Column("Id", "int")], t => new TableModel
        {
            Name = t.Name, Owner = t.Owner, Columns = t.Columns, PrimaryKey = t.PrimaryKey, ForeignKeys = [],
            Temporal = TemporalKind.SystemVersioned,
            TemporalPartner = ("history", "T_History"),
            HistoryRetention = (count, unit)
        }));

        Assert.Contains(expected, sql, StringComparison.Ordinal);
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
