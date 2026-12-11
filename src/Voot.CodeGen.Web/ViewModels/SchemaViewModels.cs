using Voot.CodeGen.Application.Models;
using Voot.CodeGen.Application.Services;
using Voot.CodeGen.Domain.Generation;
using Voot.CodeGen.Domain.Schema;
using Voot.CodeGen.Generation;
using Voot.CodeGen.Generation.Naming;

namespace Voot.CodeGen.Web.ViewModels;

/// <summary>What the schema browser renders: the picker plus the selected tables' structure.</summary>
public sealed record SchemaViewModel
{
    public required SchemaStructure Structure { get; init; }

    /// <summary>Resolves the class name and mapping-table rule using the project's own settings.</summary>
    public required NameResolver Names { get; init; }

    /// <summary>Table names currently ticked, used to render the checkbox state.</summary>
    public required HashSet<string> SelectedNames { get; init; }

    /// <summary>Set after SQL was run from this page; null on a plain view.</summary>
    public SchemaChangeResult? LastChange { get; init; }

    /// <summary>
    /// SQL changes, failed changes and deployment moves merged newest-first, each kind up to
    /// <see cref="TimelineFilter.DefaultTake"/>. The page shows the newest of the chosen kinds.
    /// </summary>
    public IReadOnlyList<TimelineEntry> Timeline { get; init; } = [];

    /// <summary>The kinds the timeline shows when the page opens.</summary>
    public TimelineKinds TimelineKinds { get; init; } = TimelineKinds.All;

    /// <summary>The open tab: <see cref="SchemaTab.Tables"/> or <see cref="SchemaTab.Timeline"/>.</summary>
    public string ActiveTab { get; init; } = SchemaTab.Timeline;

    /// <summary>The tab this address opens on when it names none, so the page can leave it out.</summary>
    public string DefaultTab { get; init; } = SchemaTab.Timeline;

    /// <summary>The schema page's own address for this view, selection and filter included.</summary>
    public string? SchemaUrl { get; init; }

    /// <summary>The CREATE TABLE script and stored procedures of each selected table, in order.</summary>
    public IReadOnlyList<TableScripts> TableScripts { get; init; } = [];

    /// <summary>
    /// The combined script still outstanding for each environment, in
    /// <see cref="DeploymentEnvironments.All"/> order.
    /// </summary>
    public IReadOnlyList<PendingScript> Pending { get; init; } = [];

    /// <summary>The SQL to put back in the editor after a failed run, so it is not lost.</summary>
    public string? SqlText { get; init; }

    public string? Title { get; init; }

    public bool SelectAll => Structure.SelectAll;

    public bool HasSelection => Structure.Selected.Count > 0;

    /// <summary>
    /// The timeline filter as it goes in the address and the page's forms, or null when the
    /// address named none; see <see cref="TimelineFilter.Carry"/>.
    /// </summary>
    public string? TimelineParameter { get; init; }
}

/// <summary>What is shown next to a selected table's structure.</summary>
/// <param name="Table">The table.</param>
/// <param name="CreateTable">The table scripted as CREATE TABLE.</param>
/// <param name="Procedures">The stored procedures the generator produces for it, or why there are none.</param>
public sealed record TableScripts(TableModel Table, string CreateTable, TableProcedureScript Procedures);

/// <summary>The schema page's tabs, as they appear in its address.</summary>
public static class SchemaTab
{
    public const string Tables = "tables";

    public const string Timeline = "timeline";

    /// <summary>
    /// The tab a page opens on when its address names none: the timeline, unless the address
    /// picks tables, which someone who picked them came to see.
    /// </summary>
    public static string Default(bool hasSelection) => hasSelection ? Tables : Timeline;

    /// <summary>The tab the address names, or <see cref="Default"/> when it names none or an unknown one.</summary>
    public static string Normalize(string? tab, bool hasSelection) =>
        string.Equals(tab, Timeline, StringComparison.OrdinalIgnoreCase) ? Timeline
        : string.Equals(tab, Tables, StringComparison.OrdinalIgnoreCase) ? Tables
        : Default(hasSelection);
}

/// <summary>
/// Formatting for the schema browser. Kept out of <c>SqlTypeMap</c> on purpose: that throws on a
/// type the generator cannot map, and the browser has to be able to show whatever is really there.
/// </summary>
public static class SchemaDisplay
{
    /// <summary>The column's type as SQL Server would declare it.</summary>
    public static string SqlType(ColumnModel column) => SchemaFormat.SqlType(column);

    /// <summary>The column's default constraint, unwrapped, or null when it has none.</summary>
    public static string? Default(ColumnModel column) => SchemaFormat.Default(column);

    /// <summary>Short badges describing a column, e.g. PK, FK, identity.</summary>
    public static IEnumerable<string> Traits(ColumnModel column)
    {
        if (column.IsPrimaryKeyMember) yield return "PK";
        if (column.IsForeignKeyMember) yield return "FK";
        if (column.IsIdentity) yield return "identity";
        if (column.IsComputed) yield return "computed";
        if (column.IsRowVersion) yield return "rowversion";
    }

    /// <summary>The foreign key a column participates in, or null when it is not part of one.</summary>
    public static ForeignKeyModel? ForeignKeyFor(TableModel table, ColumnModel column) =>
        table.ForeignKeys.FirstOrDefault(fk =>
            fk.ForeignKeyMemberColumns.Any(c =>
                string.Equals(c.Name, column.Name, StringComparison.OrdinalIgnoreCase)));

    public static string ColumnList(IEnumerable<ColumnModel> columns) =>
        string.Join(", ", columns.Select(c => c.Name));
}
