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
