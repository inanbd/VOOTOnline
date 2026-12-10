using System.Text.RegularExpressions;
using Voot.CodeGen.Domain.Projects;
using Voot.CodeGen.Domain.Schema;
using Voot.CodeGen.Generation.Emitters;

namespace Voot.CodeGen.Generation;

/// <summary>
/// The stored procedure script the generator produces for one table, or why it produces none.
/// </summary>
/// <param name="Table">The table the script is for.</param>
/// <param name="Script">The T-SQL, or null when the table is skipped.</param>
/// <param name="ProcedureNames">Schema-qualified names of the procedures the script creates.</param>
/// <param name="SkipReason">Why there is no script, worded to follow "No procedures: ".</param>
public sealed record TableProcedureScript(
    TableModel Table,
    string? Script,
    IReadOnlyList<string> ProcedureNames,
    string? SkipReason)
{
    public bool HasScript => Script is not null;
}

/// <summary>
/// Generates the stored procedures for a single table, exactly as they appear in the archive.
/// Used to show a table's procedures next to its structure, and to append them to a deployment
/// script, without running a whole generation.
/// </summary>
public static partial class TableProcedures
{
    private static readonly StoredProcedureEmitter Emitter = new();

    /// <summary>
    /// Why the generator skips a table, or null when it generates it. The same rules
    /// <see cref="CodeGenerator"/> applies, so the two never disagree.
    /// </summary>
    public static string? SkipReason(TableModel table)
    {
        ArgumentNullException.ThrowIfNull(table);

        if (!table.HasPrimaryKey)
        {
            return "the table has no primary key, which the generated data access layer requires";
        }

        var unsupported = UnsupportedColumns(table);

        return unsupported.Count > 0
            ? $"unsupported column type(s) {string.Join(", ", unsupported.Select(c => $"{c.Name} ({c.NativeType})"))}"
            : null;
    }

    /// <summary>Columns whose type the generator cannot map.</summary>
    public static IReadOnlyList<ColumnModel> UnsupportedColumns(TableModel table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return [.. table.Columns.Where(c => !Naming.SqlTypeMap.IsKnown(c.NativeType))];
    }

    /// <summary>
    /// Why the generated procedures would not run as written for this table, or null. The
    /// emitter writes names into brackets, string literals and parameter names without escaping
    /// them, so a schema, table or column name holding <c>]</c>, a quote or a line break — or a
    /// column name that cannot follow <c>@</c> — would produce broken SQL, or SQL that does
    /// something else. Such tables are left out here rather than put into a deployment script.
    /// </summary>
    public static string? NamesItCannotQuote(TableModel table)
    {
        ArgumentNullException.ThrowIfNull(table);

        var names = new List<string>();

        if (!IsQuotable(table.Owner))
        {
            names.Add($"schema {table.Owner}");
        }

        if (!IsQuotable(table.Name))
        {
            names.Add($"table {table.Name}");
        }

        names.AddRange(table.Columns
            .Where(c => !ParameterName().IsMatch(c.Name))
            .Select(c => $"column {c.Name}"));

        return names.Count == 0
            ? null
            : $"the generated SQL cannot use the name(s) {string.Join(", ", names)} as written; " +
              "names need to be letters, digits, _, @, # or $";
    }

    private static bool IsQuotable(string name) =>
        !name.Any(c => c is ']' or '\'' or '\u2028' or '\u2029' || char.IsControl(c));

    /// <param name="database">The whole schema, as the generator sees it.</param>
    /// <param name="table">The table to generate procedures for.</param>
    /// <param name="settings">The project's settings; they decide which procedures exist and how they are named.</param>
    public static TableProcedureScript Generate(DatabaseModel database, TableModel table, GenerationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(settings);

        if ((SkipReason(table) ?? NamesItCannotQuote(table)) is { } reason)
        {
            return new TableProcedureScript(table, null, [], reason);
        }

        string script;

        try
        {
            var context = new GenerationContext(database, settings);
            script = string.Concat(Emitter.Emit(table, context).Select(f => f.Content));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new TableProcedureScript(table, null, [], $"the generator failed: {ex.Message}");
        }

        var names = CreateProcedure().Matches(script)
            .Select(m => m.Groups["name"].Value.Trim())
            .ToList();

        return names.Count == 0
            ? new TableProcedureScript(table, null, [], "every stored procedure is turned off in the project's settings")
            : new TableProcedureScript(table, script, names, null);
    }

    [GeneratedRegex(@"^CREATE PROCEDURE (?<name>.+?)\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex CreateProcedure();

    /// <summary>What may follow <c>@</c> in a T-SQL variable name.</summary>
    [GeneratedRegex(@"^[\p{L}\p{Mn}\p{Mc}\p{Nd}_@#$]+$", RegexOptions.CultureInvariant)]
    private static partial Regex ParameterName();
}
