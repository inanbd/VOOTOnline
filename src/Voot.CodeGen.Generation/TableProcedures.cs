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
    /// emitter writes names into brackets, string literals, a <c>/* */</c> comment header and
    /// parameter names without escaping them. So a schema, table or column name holding
    /// <c>]</c>, a quote, a line break or a comment delimiter, or a name the emitter turns into
    /// an <c>@parameter</c> that SQL Server would not accept, would give broken SQL, or SQL
    /// that does something else. Such tables are left out here rather than put into a
    /// deployment script.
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

        var parameters = ParameterColumns(table);

        names.AddRange(table.Columns
            .Where(c => !IsQuotable(c.Name) || (parameters.Contains(c.Name) && !SqlVariableCharacters.IsValidName(c.Name)))
            .Select(c => $"column {c.Name}"));

        return names.Count == 0
            ? null
            : $"the generated SQL cannot use the name(s) {string.Join(", ", names)} as written. No name may hold ], " +
              "a quote, a line break, /* or */, and a column that becomes a parameter needs a name of letters, " +
              "digits, _, @, # or $";
    }

    /// <summary>
    /// The columns that can become <c>@parameters</c>: the key, the foreign key columns and every
    /// column a procedure can write. Computed and rowversion columns outside the key are only
    /// ever read, by their bracketed name. This is wider than what the emitter uses for a given
    /// project's settings, so it never lets a parameter through unchecked.
    /// </summary>
    private static HashSet<string> ParameterColumns(TableModel table) => new(
        (table.PrimaryKey?.MemberColumns ?? [])
            .Concat(table.ForeignKeyColumns)
            .Concat(table.Columns.Where(c => !c.IsComputed && !c.IsRowVersion))
            .Select(c => c.Name),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// True when the name can go inside brackets, an <c>N'...'</c> literal and a block comment
    /// unchanged. Block comments nest in T-SQL, so <c>/*</c> or <c>*/</c> in a name would end the
    /// emitter's comment header early, or never.
    /// </summary>
    private static bool IsQuotable(string name) =>
        !name.Any(c => c is ']' or '\'' or '\u2028' or '\u2029' || char.IsControl(c)) &&
        !name.Contains("/*", StringComparison.Ordinal) &&
        !name.Contains("*/", StringComparison.Ordinal);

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
}
