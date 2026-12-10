using Voot.CodeGen.Application.Models;
using Voot.CodeGen.Application.Services;
using Voot.CodeGen.Domain.Generation;
using Voot.CodeGen.Domain.Projects;
using Voot.CodeGen.Domain.Schema;
using Voot.CodeGen.Generation.Tests;

namespace Voot.CodeGen.Application.Tests;

public class TableReferenceTests
{
    private static IReadOnlyList<string> Names(string script) =>
        [.. SqlScriptInspector.FindTableReferences(script)
            .Select(r => (r.Schema is null ? "" : r.Schema + ".") + r.Name + (r.IsDefinite ? "" : "?"))];

    [Fact]
    public void Finds_tables_that_are_created_altered_and_dropped()
    {
        var names = Names("""
            CREATE TABLE dbo.tbl_A (Id int);
            ALTER TABLE tbl_B ADD X int;
            DROP TABLE [sales].[tbl_C];
            """);

        Assert.Equal(["dbo.tbl_A", "tbl_B", "sales.tbl_C"], names);
    }

    [Fact]
    public void Reads_bracketed_quoted_and_three_part_names()
    {
        var names = Names("""
            ALTER TABLE [dbo].[Order Lines] ADD X int;
            ALTER TABLE "dbo"."Weird]Name" ADD Y int;
            ALTER TABLE Shop.dbo.tbl_D ADD Z int;
            ALTER TABLE Shop..tbl_E ADD Z int;
            ALTER TABLE [a]]b] ADD Z int;
            ALTER TABLE dbo . tbl_F ADD Z int;
            """);

        Assert.Equal(["dbo.Order Lines", "dbo.Weird]Name", "dbo.tbl_D", "tbl_E", "a]b", "dbo.tbl_F"], names);
    }

    [Fact]
    public void Reads_every_table_of_a_drop_list_and_skips_if_exists()
    {
        Assert.Equal(["tbl_A", "dbo.tbl_B", "tbl_C"], Names("DROP TABLE IF EXISTS tbl_A, dbo.tbl_B ,[tbl_C];"));
    }

    [Fact]
    public void Ignores_text_in_comments_strings_and_dynamic_sql()
    {
        var names = Names("""
            -- ALTER TABLE tbl_Commented ADD X int;
            /* DROP TABLE tbl_Blocked; /* nested */ */
            PRINT 'CREATE TABLE tbl_InString (Id int)';
            EXEC ('ALTER TABLE tbl_Dynamic ADD X int');
            SELECT [ALTER TABLE tbl_Bracketed] = 1;
            """);

        Assert.Empty(names);
    }

    [Fact]
    public void Ignores_temporary_tables_table_types_and_table_variables()
    {
        var names = Names("""
            CREATE TABLE #work (Id int);
            DROP TABLE #work;
            CREATE TYPE dbo.IdList AS TABLE (Id int);
            DECLARE @t TABLE (Id int);
            """);

        Assert.Empty(names);
    }

    [Fact]
    public void Matches_keywords_in_any_case_and_across_lines()
    {
        Assert.Equal(["dbo.tbl_A"], Names("alter\n\ttable\n  /* why */ dbo.tbl_A add X int;"));
    }

    [Fact]
    public void Reads_the_table_behind_a_column_or_index_rename()
    {
        var names = Names("""
            EXEC sp_rename 'dbo.tbl_A.OldName', 'NewName', 'COLUMN';
            EXEC sys.sp_rename @objname = N'[tbl_B].[IX_Old]', @newname = N'IX_New', @objtype = N'INDEX';
            """);

        Assert.Equal(["dbo.tbl_A?", "tbl_B?"], names);
    }

    [Fact]
    public void Reads_both_names_of_an_object_rename()
    {
        Assert.Equal(["sales.tbl_Old?", "sales.tbl_New?"], Names("EXEC sp_rename 'sales.tbl_Old', 'tbl_New';"));
    }

    [Fact]
    public void Skips_a_rename_whose_name_is_not_a_literal()
    {
        Assert.Empty(Names("DECLARE @n sysname = N'dbo.tbl_A'; EXEC sp_rename @n, 'tbl_B';"));
    }

    [Fact]
    public void Reads_a_rename_called_by_a_bracketed_name_once()
    {
        var names = Names("""
            EXEC [sys].[sp_rename] N'dbo.Invoice.Total', N'Amount', N'COLUMN';
            EXECUTE [sp_rename] 'sales.Order.IX_A', 'IX_B', 'INDEX';
            EXEC sys.sp_rename 'dbo.tbl_C.X', 'Y', 'COLUMN';
            EXEC [other].[sp_rename] 'dbo.tbl_D.X', 'Y', 'COLUMN';
            """);

        Assert.Equal(["dbo.tbl_C?", "dbo.Invoice?", "sales.Order?"], names);
    }

    [Fact]
    public void Reads_both_names_of_a_schema_transfer()
    {
        Assert.Equal(["dbo.Invoice?", "sales.Invoice?"], Names("ALTER SCHEMA sales TRANSFER dbo.Invoice;"));
        Assert.Equal(["Invoice?", "archive.Invoice?"], Names("ALTER SCHEMA [archive] TRANSFER OBJECT :: [Invoice];"));
        Assert.Empty(Names("ALTER SCHEMA sales TRANSFER TYPE::dbo.Code;"));
        Assert.Empty(Names("ALTER SCHEMA sales AUTHORIZATION bob;"));
    }

    [Fact]
    public void Survives_an_unterminated_name()
    {
        Assert.Empty(Names("ALTER TABLE [dbo"));
        Assert.Empty(Names("ALTER TABLE"));
        Assert.Empty(Names("EXEC [sp_rename"));
        Assert.Empty(Names("ALTER SCHEMA [x"));
        Assert.Empty(Names("ALTER SCHEMA x TRANSFER"));
    }
}

public class ChangeImpactTests
{
    private static TableModel Table(string name, params ColumnModel[] columns) => new()
    {
        Name = name,
        Owner = "dbo",
        Columns = columns,
        PrimaryKey = null,
        ForeignKeys = []
    };

    private static ColumnModel Column(string table, string name, string type = "int", bool nullable = false) =>
        TestSchema.Column(table, name, 0, type, SqlDataType.Int, nullable: nullable);

    private static DatabaseModel Database(params TableModel[] tables) => new() { Name = "Shop", Tables = tables };

    [Fact]
    public void Reports_added_altered_and_dropped_tables()
    {
        var before = Database(
            Table("tbl_Same", Column("tbl_Same", "Id")),
            Table("tbl_Altered", Column("tbl_Altered", "Id")),
            Table("tbl_Dropped", Column("tbl_Dropped", "Id")));

        var after = Database(
            Table("tbl_Added", Column("tbl_Added", "Id")),
            Table("tbl_Same", Column("tbl_Same", "Id")),
            Table("tbl_Altered", Column("tbl_Altered", "Id"), Column("tbl_Altered", "Extra", nullable: true)));

        Assert.Equal(
            ["dbo.tbl_Added", "dbo.tbl_Altered", "dbo.tbl_Dropped"],
            ChangeImpact.TouchedTableKeys(before, after));
    }

    [Fact]
    public void Leaves_a_same_named_table_in_another_schema_alone()
    {
        TableModel InSchema(string owner, params ColumnModel[] columns) =>
            new() { Name = "Invoice", Owner = owner, Columns = columns, PrimaryKey = null, ForeignKeys = [] };

        var before = Database(
            InSchema("dbo", Column("Invoice", "Id")),
            InSchema("archive", Column("Invoice", "Id")));

        var after = Database(
            InSchema("dbo", Column("Invoice", "Id"), Column("Invoice", "Total", nullable: true)),
            InSchema("archive", Column("Invoice", "Id")));

        Assert.Equal(["dbo.Invoice"], ChangeImpact.TouchedTableKeys(before, after));
        Assert.Equal(["dbo.Invoice"], GenerationScopePlanner.ChangedTableKeys(before, after));
    }

    [Fact]
    public void Reports_a_table_whose_foreign_keys_changed()
    {
        var before = TestSchema.Build();
        var user = before.FindTable("tbl_User")!;

        var withoutForeignKey = new TableModel
        {
            Name = user.Name,
            Owner = user.Owner,
            Columns = user.Columns,
            PrimaryKey = user.PrimaryKey,
            ForeignKeys = []
        };

        var after = new DatabaseModel
        {
            Name = before.Name,
            Tables = [.. before.Tables.Select(t => t.Name == "tbl_User" ? withoutForeignKey : t)]
        };

        Assert.Equal(["dbo.tbl_User"], ChangeImpact.TouchedTableKeys(before, after));
    }

    [Fact]
    public void Reports_nothing_for_a_change_that_left_the_structure_alone()
    {
        var schema = TestSchema.Build();
        Assert.Empty(ChangeImpact.TouchedTableKeys(schema, TestSchema.Build()));
    }
}

public class ChangedTableResolverTests
{
    private static ChangeRequest Change(string sql, string? affected = null) => new()
    {
        ProjectId = Guid.NewGuid(),
        SubmittedByUserId = "u1",
        SqlText = sql,
        Status = ChangeRequestStatus.Applied,
        AffectedTables = TestRecords.Recorded(affected)
    };

    [Fact]
    public void Affected_table_keys_round_trip_and_distinguish_none_from_unknown()
    {
        var change = Change("SELECT 1;");
        Assert.Null(change.AffectedTableKeys);

        change.SetAffectedTables([]);
        Assert.NotNull(change.AffectedTableKeys);
        Assert.Empty(change.AffectedTableKeys!);

        // Exact: a case-sensitive database can hold both, and SQL Server keeps leading and
        // trailing spaces and line breaks in bracketed names.
        change.SetAffectedTables(["dbo.tbl_A", "DBO.TBL_A", "dbo.tbl_A", "", "dbo.trail ", "dbo.Multi\nLine"]);
        Assert.Equal(["dbo.tbl_A", "DBO.TBL_A", "dbo.trail ", "dbo.Multi\nLine"], change.AffectedTableKeys);
    }

    [Fact]
    public void Treats_an_unreadable_record_as_not_recorded()
    {
        Assert.Null(Change("SELECT 1;").AffectedTableKeys);
        Assert.Null(new ChangeRequest
        {
            ProjectId = Guid.NewGuid(),
            SubmittedByUserId = "u1",
            SqlText = "SELECT 1;",
            AffectedTables = "dbo.tbl_User"
        }.AffectedTableKeys);
    }

    [Fact]
    public void Matches_recorded_keys_exactly_before_ignoring_case()
    {
        TableModel Named(string name) => new() { Name = name, Owner = "dbo", Columns = [], ForeignKeys = [] };
        var database = new DatabaseModel { Name = "Shop", Tables = [Named("A"), Named("a"), Named("Other")] };

        var exact = ChangedTableResolver.Resolve([Change("", "dbo.A")], database);
        Assert.Equal(["A"], exact.Tables.Select(t => t.Name));

        var renamedCase = ChangedTableResolver.Resolve([Change("", "dbo.OTHER")], database);
        Assert.Equal(["Other"], renamedCase.Tables.Select(t => t.Name));
        Assert.Empty(renamedCase.Missing);
    }

    [Fact]
    public void Uses_the_recorded_tables_rather_than_the_script()
    {
        // The script names tbl_Role, but what was recorded is what the server actually did.
        var resolved = ChangedTableResolver.Resolve(
            [Change("ALTER TABLE tbl_Role ADD X int;", "dbo.tbl_User")], TestSchema.Build());

        Assert.Equal(["tbl_User"], resolved.Tables.Select(t => t.Name));
        Assert.Equal(0, resolved.ChangesReadFromScript);
    }

    [Fact]
    public void Reads_the_script_of_a_change_with_nothing_recorded()
    {
        var resolved = ChangedTableResolver.Resolve(
            [Change("ALTER TABLE tbl_Role ADD X int;")], TestSchema.Build());

        Assert.Equal(["tbl_Role"], resolved.Tables.Select(t => t.Name));
        Assert.Equal(1, resolved.ChangesReadFromScript);
    }

    [Fact]
    public void Lists_each_table_once_in_schema_order()
    {
        var resolved = ChangedTableResolver.Resolve(
            [
                Change("", "dbo.tbl_User_Role\ndbo.tbl_Country"),
                Change("ALTER TABLE dbo.tbl_Country ADD X int; ALTER TABLE tbl_User ADD Y int;")
            ],
            TestSchema.Build());

        Assert.Equal(["tbl_Country", "tbl_User", "tbl_User_Role"], resolved.Tables.Select(t => t.Name));
    }

    [Fact]
    public void Reports_tables_that_are_no_longer_there()
    {
        var resolved = ChangedTableResolver.Resolve(
            [Change("", "dbo.tbl_Gone"), Change("DROP TABLE dbo.tbl_AlsoGone;")],
            TestSchema.Build());

        Assert.Empty(resolved.Tables);
        Assert.Equal(["dbo.tbl_AlsoGone", "dbo.tbl_Gone"], resolved.Missing);
    }

    [Fact]
    public void Does_not_report_a_table_dropped_and_created_again_as_missing()
    {
        var resolved = ChangedTableResolver.Resolve(
            [Change("DROP TABLE dbo.tbl_Country; CREATE TABLE dbo.tbl_Country (CountryId int);")],
            TestSchema.Build());

        Assert.Equal(["tbl_Country"], resolved.Tables.Select(t => t.Name));
        Assert.Empty(resolved.Missing);
    }

    [Fact]
    public void Does_not_report_a_renamed_object_that_was_not_a_table()
    {
        var resolved = ChangedTableResolver.Resolve(
            [Change("EXEC sp_rename 'dbo.PK_Old', 'PK_New';")], TestSchema.Build());

        Assert.True(resolved.IsEmpty);
    }

    [Fact]
    public void Matches_an_unqualified_name_to_dbo_first()
    {
        var dboTable = new TableModel { Name = "tbl_X", Owner = "dbo", Columns = [], ForeignKeys = [] };
        var otherTable = new TableModel { Name = "tbl_X", Owner = "sales", Columns = [], ForeignKeys = [] };
        var onlyOther = new TableModel { Name = "tbl_Y", Owner = "sales", Columns = [], ForeignKeys = [] };
        var database = new DatabaseModel { Name = "Shop", Tables = [dboTable, otherTable, onlyOther] };

        var resolved = ChangedTableResolver.Resolve(
            [Change("ALTER TABLE tbl_X ADD A int; ALTER TABLE tbl_Y ADD B int;")], database);

        Assert.Equal(["dbo.tbl_X", "sales.tbl_Y"], resolved.Tables.Select(t => $"{t.Owner}.{t.Name}"));
    }

    [Fact]
    public void Handles_tables_whose_names_differ_only_in_case()
    {
        // A case-sensitive database can hold both.
        var upper = new TableModel { Name = "Item", Owner = "dbo", Columns = [], ForeignKeys = [] };
        var lower = new TableModel { Name = "item", Owner = "dbo", Columns = [], ForeignKeys = [] };
        var database = new DatabaseModel { Name = "Shop", Tables = [upper, lower] };

        var resolved = ChangedTableResolver.Resolve([Change("", "dbo.Item")], database);

        Assert.NotEmpty(resolved.Tables);
    }
}

public class ProcedureSectionTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 22, 10, 0, 0, TimeSpan.Zero);

    private static ChangeRequest Change(string sql, string? affected) => new()
    {
        ProjectId = Guid.NewGuid(),
        SubmittedByUserId = "u1",
        SqlText = sql,
        Status = ChangeRequestStatus.Applied,
        AffectedTables = TestRecords.Recorded(affected),
        SubmittedUtc = Now,
        AppliedUtc = Now
    };

    private static ProcedureSection? Section(GenerationSettings settings, params ChangeRequest[] changes)
    {
        var database = TestSchema.Build();
        return PendingScriptBuilder.BuildProcedureSection(
            ChangedTableResolver.Resolve(changes, database), database, settings);
    }

    [Fact]
    public void Offers_nothing_when_no_change_touched_a_table()
    {
        Assert.Null(Section(new GenerationSettings(), Change("UPDATE tbl_User SET Balance = 0;", "")));
    }

    [Fact]
    public void Offers_nothing_when_only_skipped_or_missing_tables_were_touched()
    {
        Assert.Null(Section(new GenerationSettings(), Change("", "dbo.tbl_AuditLog\ndbo.tbl_Gone")));
    }

    [Fact]
    public void Appends_the_procedures_of_each_touched_table()
    {
        var section = Section(new GenerationSettings(), Change("", "dbo.tbl_User\ndbo.tbl_Country"));

        Assert.NotNull(section);
        Assert.Equal(["[dbo].[tbl_Country]", "[dbo].[tbl_User]"], section!.Tables);
        Assert.Contains("Stored procedures for 2 tables the changes above touched", section.Sql, StringComparison.Ordinal);
        Assert.Contains("-- Procedures for [dbo].[tbl_User]", section.Sql, StringComparison.Ordinal);
        Assert.Contains("-- Procedures for [dbo].[tbl_Country]", section.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("-- Procedures for [dbo].[tbl_Role]", section.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Always_drops_a_procedure_before_creating_it()
    {
        // The procedures already exist wherever an altered table does.
        var settings = new GenerationSettings { IncludeDropStatements = false };

        var section = Section(settings, Change("", "dbo.tbl_Country"));

        Assert.Contains("DROP PROCEDURE [dbo].", section!.Sql, StringComparison.Ordinal);
        Assert.False(settings.IncludeDropStatements, "the project's own settings must not be changed");
    }

    [Fact]
    public void Explains_skipped_missing_and_script_read_tables()
    {
        var section = Section(
            new GenerationSettings(),
            Change("", "dbo.tbl_Country\ndbo.tbl_AuditLog\ndbo.tbl_Gone"),
            Change("ALTER TABLE tbl_Role ADD X int;", null));

        Assert.Contains("-- No procedures for [dbo].[tbl_AuditLog]: the table has no primary key", section!.Sql, StringComparison.Ordinal);
        Assert.Contains("dropped or renamed", section.Sql, StringComparison.Ordinal);
        Assert.Contains("dbo.tbl_Gone", section.Sql, StringComparison.Ordinal);
        Assert.Contains("-- 1 change predates table tracking", section.Sql, StringComparison.Ordinal);
        Assert.Contains("-- Procedures for [dbo].[tbl_Role]", section.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Lists_the_tables_and_their_procedure_counts_in_the_header()
    {
        var section = Section(new GenerationSettings(), Change("", "dbo.tbl_Country"));

        Assert.Matches(@"--   \[dbo\]\.\[tbl_Country\] \(\d+ procedures\)", section!.Sql);
    }

    [Fact]
    public void The_section_follows_the_changes_it_belongs_to()
    {
        var changes = new[] { Change("ALTER TABLE tbl_Country ADD Code char(2) NULL;", "dbo.tbl_Country") };
        var database = TestSchema.Build();

        var script = PendingScriptBuilder.Build("Shop", DeploymentEnvironment.Production, changes, Now);
        var section = PendingScriptBuilder.BuildProcedureSection(
            ChangedTableResolver.Resolve(changes, database), database, new GenerationSettings());

        var combined = script + section!.Sql;

        Assert.True(
            combined.IndexOf("ADD Code", StringComparison.Ordinal) < combined.IndexOf("CREATE PROCEDURE", StringComparison.Ordinal),
            "the procedures must come after the change that alters their table");
    }
}

/// <summary>Turns a test's newline-separated list of table keys into the stored form.</summary>
internal static class TestRecords
{
    public static string? Recorded(string? lines)
    {
        if (lines is null)
        {
            return null;
        }

        var change = new ChangeRequest { ProjectId = Guid.NewGuid(), SubmittedByUserId = "u1", SqlText = "" };
        change.SetAffectedTables(lines.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        return change.AffectedTables;
    }
}
