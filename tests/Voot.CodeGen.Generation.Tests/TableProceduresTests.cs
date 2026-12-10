using Voot.CodeGen.Domain.Projects;
using Voot.CodeGen.Domain.Schema;

namespace Voot.CodeGen.Generation.Tests;

public class TableProceduresTests
{
    private static readonly DatabaseModel Schema = TestSchema.Build();

    private static TableModel Table(string name) => Schema.FindTable(name)!;

    [Fact]
    public void Produces_the_same_script_as_the_archive()
    {
        var settings = new GenerationSettings();
        var archive = new CodeGenerator().Generate(Schema, settings);
        var fromArchive = archive.Files.Single(f => f.Emitter == "StoredProcedures" && f.TableName == "tbl_User");

        var script = TableProcedures.Generate(Schema, Table("tbl_User"), settings);

        Assert.True(script.HasScript);
        Assert.Equal(fromArchive.Content, script.Script);
        Assert.Null(script.SkipReason);
    }

    [Fact]
    public void Names_every_procedure_the_script_creates()
    {
        var script = TableProcedures.Generate(Schema, Table("tbl_User"), new GenerationSettings());

        var created = script.Script!.Split('\n').Count(l => l.StartsWith("CREATE PROCEDURE ", StringComparison.Ordinal));

        Assert.Equal(created, script.ProcedureNames.Count);
        Assert.All(script.ProcedureNames, n => Assert.StartsWith("[dbo].[", n, StringComparison.Ordinal));
        Assert.Contains(script.ProcedureNames, n => n.Contains("Insert", StringComparison.Ordinal));
    }

    [Fact]
    public void Follows_the_projects_procedure_settings()
    {
        var all = TableProcedures.Generate(Schema, Table("tbl_User"), new GenerationSettings());
        var fewer = TableProcedures.Generate(
            Schema, Table("tbl_User"), new GenerationSettings { IncludeSelectPaged = false, IncludeSelectByQuery = false });

        Assert.True(fewer.ProcedureNames.Count < all.ProcedureNames.Count);
    }

    [Fact]
    public void Explains_a_table_without_a_primary_key()
    {
        var script = TableProcedures.Generate(Schema, Table("tbl_AuditLog"), new GenerationSettings());

        Assert.False(script.HasScript);
        Assert.Empty(script.ProcedureNames);
        Assert.Contains("no primary key", script.SkipReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Explains_a_table_with_a_type_the_generator_cannot_map()
    {
        var id = TestSchema.Column("tbl_Place", "PlaceId", 0, "int", SqlDataType.Int, primaryKey: true);
        var shape = TestSchema.Column("tbl_Place", "Shape", 1, "geography", SqlDataType.Unknown);
        var table = new TableModel
        {
            Name = "tbl_Place",
            Owner = "dbo",
            Columns = [id, shape],
            PrimaryKey = new PrimaryKeyModel { Name = "PK_Place", MemberColumns = [id] },
            ForeignKeys = []
        };

        var script = TableProcedures.Generate(Schema, table, new GenerationSettings());

        Assert.False(script.HasScript);
        Assert.Contains("Shape (geography)", script.SkipReason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("o'x", "tbl_Place", "PlaceId", "schema o'x")]
    [InlineData("dbo", "tbl]Place", "PlaceId", "table tbl]Place")]
    [InlineData("dbo", "tbl_Place\nDROP TABLE x", "PlaceId", "table tbl_Place")]
    [InlineData("dbo", "tbl_Place", "Place Id", "column Place Id")]
    [InlineData("dbo", "tbl_Place", "Place'Id", "column Place'Id")]
    [InlineData("dbo", "Inv*/ DROP TABLE dbo.Victim /*", "PlaceId", "table Inv*/ DROP TABLE dbo.Victim /*")]
    [InlineData("dbo", "c/*d", "PlaceId", "table c/*d")]
    [InlineData("x*/y", "tbl_Place", "PlaceId", "schema x*/y")]
    [InlineData("dbo", "tbl_Place", "k\u2C65", "column k\u2C65")]
    [InlineData("dbo", "tbl_Place", "k\u1C90", "column k\u1C90")]
    [InlineData("dbo", "tbl_Place", "a\uD801\uDC00", "column a\uD801\uDC00")]
    public void Leaves_out_a_table_whose_names_the_procedures_cannot_quote(
        string owner, string name, string column, string expected)
    {
        var id = TestSchema.Column(name, column, 0, "int", SqlDataType.Int, primaryKey: true);
        var table = new TableModel
        {
            Name = name,
            Owner = owner,
            Columns = [id],
            PrimaryKey = new PrimaryKeyModel { Name = "PK_Place", MemberColumns = [id] },
            ForeignKeys = []
        };

        var script = TableProcedures.Generate(Schema, table, new GenerationSettings());

        Assert.False(script.HasScript);
        Assert.Contains(expected, script.SkipReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Accepts_names_a_variable_can_carry()
    {
        var id = TestSchema.Column("tbl_Ünï", "1st_Id$#", 0, "int", SqlDataType.Int, primaryKey: true);
        var table = new TableModel
        {
            Name = "tbl_Ünï",
            Owner = "sales",
            Columns = [id],
            PrimaryKey = new PrimaryKeyModel { Name = "PK_x", MemberColumns = [id] },
            ForeignKeys = []
        };

        Assert.Null(TableProcedures.NamesItCannotQuote(table));
    }

    [Theory]
    [InlineData("Größe")]
    [InlineData("Ca\u0301fe")]
    [InlineData("\u0928\u093E\u092E")]
    [InlineData("\u0661\u0662")]
    public void Accepts_letters_marks_and_digits_sql_server_knows(string name)
    {
        var id = TestSchema.Column("T", name, 0, "int", SqlDataType.Int, primaryKey: true);
        var table = new TableModel
        {
            Name = "T", Owner = "dbo", Columns = [id],
            PrimaryKey = new PrimaryKeyModel { Name = "PK_T", MemberColumns = [id] }, ForeignKeys = []
        };

        Assert.Null(TableProcedures.NamesItCannotQuote(table));
    }

    [Fact]
    public void Checks_only_columns_that_become_parameters_against_variable_rules()
    {
        // Computed and rowversion columns are only read, by their bracketed name.
        var id = TestSchema.Column("Person", "Id", 0, "int", SqlDataType.Int, identity: true, primaryKey: true);
        var first = TestSchema.Column("Person", "FirstName", 1, "nvarchar", SqlDataType.NVarChar, size: 50);
        var full = new ColumnModel
        {
            Name = "Full Name", Ordinal = 2, NativeType = "nvarchar", DataType = SqlDataType.NVarChar, Size = 101,
            IsComputed = true, ComputedDefinition = "([FirstName])", AllowDbNull = true, TableName = "Person"
        };
        var version = new ColumnModel
        {
            Name = "Row Version", Ordinal = 3, NativeType = "timestamp", DataType = SqlDataType.Timestamp, Size = 8,
            IsRowVersion = true, TableName = "Person"
        };
        var table = new TableModel
        {
            Name = "Person", Owner = "dbo", Columns = [id, first, full, version],
            PrimaryKey = new PrimaryKeyModel { Name = "PK_Person", MemberColumns = [id] }, ForeignKeys = []
        };

        Assert.Null(TableProcedures.NamesItCannotQuote(table));
        Assert.True(TableProcedures.Generate(Schema, table, new GenerationSettings()).HasScript);

        // Still checked for what breaks brackets and literals.
        var quoted = new ColumnModel
        {
            Name = "Full]Name", Ordinal = 2, NativeType = "nvarchar", DataType = SqlDataType.NVarChar, Size = 101,
            IsComputed = true, ComputedDefinition = "([FirstName])", AllowDbNull = true, TableName = "Person"
        };
        var broken = new TableModel
        {
            Name = "Person", Owner = "dbo", Columns = [id, first, quoted],
            PrimaryKey = new PrimaryKeyModel { Name = "PK_Person", MemberColumns = [id] }, ForeignKeys = []
        };

        Assert.Contains("column Full]Name", TableProcedures.NamesItCannotQuote(broken), StringComparison.Ordinal);
    }

    [Fact]
    public void Keeps_comment_delimiters_in_names_out_of_the_procedure_header()
    {
        var id = TestSchema.Column("a*/b", "Id", 0, "int", SqlDataType.Int, primaryKey: true);
        var table = new TableModel
        {
            Name = "a*/b", Owner = "x/*y", Columns = [id],
            PrimaryKey = new PrimaryKeyModel { Name = "PK", MemberColumns = [id] }, ForeignKeys = []
        };
        var database = new DatabaseModel { Name = "Db", Tables = [table] };

        var file = new CodeGenerator().Generate(database, new GenerationSettings())
            .Files.Single(f => f.Emitter == "StoredProcedures");

        var headers = file.Content.Split('\n').Where(l => l.StartsWith("/******", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(headers);
        Assert.All(headers, h =>
        {
            Assert.Contains("[x/ *y].[", h, StringComparison.Ordinal);
            Assert.Equal(1, CountOf(h, "/*"));
            Assert.Equal(1, CountOf(h, "*/"));
        });
    }

    private static int CountOf(string text, string value)
    {
        var count = 0;

        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + 1, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    [Fact]
    public void Explains_when_every_procedure_is_turned_off()
    {
        var settings = new GenerationSettings
        {
            IncludeInsert = false,
            IncludeUpdate = false,
            IncludeDelete = false,
            IncludeSelect = false,
            IncludeSelectAll = false,
            IncludeSelectPaged = false,
            IncludeSelectByForeignKey = false,
            IncludeDeleteByForeignKey = false,
            IncludeSelectByQuery = false,
            IncludeMaxAndRowCount = false
        };

        var script = TableProcedures.Generate(Schema, Table("tbl_User"), settings);

        Assert.False(script.HasScript);
        Assert.Contains("turned off", script.SkipReason, StringComparison.Ordinal);
    }

    [Fact]
    public void Agrees_with_the_generator_about_which_tables_it_skips()
    {
        var result = new CodeGenerator().Generate(Schema, new GenerationSettings());

        foreach (var table in Schema.Tables)
        {
            var generated = result.Files.Any(f => f.TableName == table.Name && f.Emitter == "StoredProcedures");
            Assert.Equal(generated, TableProcedures.SkipReason(table) is null);
        }
    }
}
