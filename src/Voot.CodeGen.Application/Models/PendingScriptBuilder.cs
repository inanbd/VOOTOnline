using System.Globalization;
using System.Text;
using Voot.CodeGen.Domain.Generation;
using Voot.CodeGen.Domain.Projects;
using Voot.CodeGen.Domain.Schema;
using Voot.CodeGen.Generation;

namespace Voot.CodeGen.Application.Models;

/// <summary>The stored procedures appended to a pending script.</summary>
/// <param name="Sql">The section to append after the changes.</param>
/// <param name="Tables">Qualified names of the tables whose procedures it contains.</param>
public sealed record ProcedureSection(string Sql, IReadOnlyList<string> Tables);

/// <summary>
/// Stitches the changes still outstanding for an environment into one replayable script,
/// oldest first, with a header per change saying where it came from.
/// </summary>
public static class PendingScriptBuilder
{
    public static string Build(
        string projectName,
        DeploymentEnvironment environment,
        IReadOnlyList<ChangeRequest> pending,
        DateTimeOffset generatedUtc)
    {
        ArgumentNullException.ThrowIfNull(pending);

        var label = environment == DeploymentEnvironment.Development ? "development" : "production";
        var builder = new StringBuilder();

        builder.Append("-- ").Append(new string('=', 68)).Append('\n');
        builder.Append("-- Pending for ").Append(label).Append(": ")
            .Append(pending.Count).Append(pending.Count == 1 ? " change" : " changes").Append('\n');
        builder.Append("-- Project: ").Append(SchemaFormat.CommentText(projectName)).Append('\n');
        builder.Append("-- Generated: ")
            .Append(generatedUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
            .Append(" UTC\n");
        builder.Append("-- Ordered oldest first; run in this order.\n");
        builder.Append("-- ").Append(new string('=', 68)).Append("\n\n");

        if (pending.Count == 0)
        {
            builder.Append("-- Nothing outstanding: every applied change is already marked as reaching ")
                .Append(label).Append(".\n");
            return builder.ToString();
        }

        foreach (var change in pending)
        {
            var when = (change.AppliedUtc ?? change.SubmittedUtc)
                .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

            builder.Append("-- ---------------------------------------------------------------\n");
            builder.Append("-- ").Append(when).Append(" UTC");

            if (!string.IsNullOrWhiteSpace(change.SubmittedByUserName))
            {
                builder.Append(" by ").Append(SchemaFormat.CommentText(change.SubmittedByUserName));
            }

            builder.Append('\n');

            if (!string.IsNullOrWhiteSpace(change.Title))
            {
                builder.Append("-- ").Append(SchemaFormat.CommentText(change.Title)).Append('\n');
            }

            if (!string.IsNullOrWhiteSpace(change.StructureSummary))
            {
                builder.Append("-- ").Append(SchemaFormat.CommentText(change.StructureSummary)).Append('\n');
            }

            builder.Append("-- ---------------------------------------------------------------\n");
            builder.Append(change.SqlText.TrimEnd()).Append('\n');

            // A GO between changes keeps each script in its own batch, so a CREATE PROCEDURE or
            // a CREATE SCHEMA in one does not swallow the next.
            if (!EndsWithBatchSeparator(change.SqlText))
            {
                builder.Append("GO\n");
            }

            builder.Append('\n');
        }

        return builder.ToString();
    }

    /// <summary>
    /// The stored procedures of the tables the pending changes touched, to append after the
    /// changes themselves. Generated from each table's current structure with the project's
    /// settings, as they appear in the code archive, except that each procedure is always
    /// dropped first: the procedures already exist wherever an altered table does, and a bare
    /// <c>CREATE PROCEDURE</c> would fail there.
    /// </summary>
    /// <returns>The section and the tables it covers, or null when no touched table has procedures.</returns>
    public static ProcedureSection? BuildProcedureSection(
        ChangedTableSet tables, DatabaseModel database, GenerationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(settings);

        var deploySettings = settings.Clone();
        deploySettings.IncludeDropStatements = true;

        var scripts = tables.Tables
            .Select(t => TableProcedures.Generate(database, t, deploySettings))
            .ToList();

        var generated = scripts.Where(s => s.HasScript).ToList();

        if (generated.Count == 0)
        {
            return null;
        }

        var builder = new StringBuilder();
        var count = generated.Count;

        builder.Append("-- ").Append(new string('=', 68)).Append('\n');
        builder.Append("-- Stored procedures for ").Append(count).Append(count == 1 ? " table" : " tables")
            .Append(" the changes above touched\n");
        builder.Append("-- Generated from each table's current structure, as in the code archive.\n");
        builder.Append("-- Each procedure is dropped first when it exists, so this replaces it.\n");
        builder.Append("-- ").Append(new string('=', 68)).Append('\n');

        foreach (var script in generated)
        {
            builder.Append("--   ").Append(SchemaFormat.CommentText(script.Table.QualifiedName))
                .Append(" (").Append(script.ProcedureNames.Count)
                .Append(script.ProcedureNames.Count == 1 ? " procedure)" : " procedures)").Append('\n');
        }

        foreach (var skipped in scripts.Where(s => !s.HasScript))
        {
            builder.Append("-- No procedures for ").Append(SchemaFormat.CommentText(skipped.Table.QualifiedName))
                .Append(": ").Append(SchemaFormat.CommentText(skipped.SkipReason)).Append(".\n");
        }

        if (tables.Missing.Count > 0)
        {
            builder.Append("-- Not in the database any more (dropped or renamed), so nothing is generated for: ")
                .Append(SchemaFormat.CommentText(string.Join(", ", tables.Missing))).Append(".\n")
                .Append("-- Drop their procedures by hand if they are no longer needed.\n");
        }

        if (tables.ChangesReadFromScript > 0)
        {
            builder.Append("-- ").Append(tables.ChangesReadFromScript)
                .Append(tables.ChangesReadFromScript == 1 ? " change predates" : " changes predate")
                .Append(" table tracking, so its tables were read from the script text.\n");
        }

        builder.Append("-- ").Append(new string('=', 68)).Append("\n\n");

        foreach (var script in generated)
        {
            builder.Append(script.Script!.TrimEnd()).Append("\n\n");
        }

        return new ProcedureSection(builder.ToString(), [.. generated.Select(s => s.Table.QualifiedName)]);
    }

    private static bool EndsWithBatchSeparator(string sql)
    {
        var lastLine = sql.TrimEnd().Split('\n').LastOrDefault()?.Trim();

        return lastLine is not null
            && lastLine.StartsWith("GO", StringComparison.OrdinalIgnoreCase)
            && lastLine.Length <= 4;
    }
}
