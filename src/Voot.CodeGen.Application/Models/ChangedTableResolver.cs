using Voot.CodeGen.Domain.Generation;
using Voot.CodeGen.Domain.Schema;
using Voot.CodeGen.Generation;

namespace Voot.CodeGen.Application.Models;

/// <summary>The tables a set of changes touched, matched against the database as it is now.</summary>
/// <param name="Tables">Touched tables still in the database, in schema order.</param>
/// <param name="Missing">Tables the changes named that are no longer in the database: dropped or renamed.</param>
/// <param name="ChangesReadFromScript">
/// Changes applied before the tables a change touched were recorded, whose tables were read
/// from the script text instead.
/// </param>
public sealed record ChangedTableSet(
    IReadOnlyList<TableModel> Tables,
    IReadOnlyList<string> Missing,
    int ChangesReadFromScript)
{
    public static readonly ChangedTableSet Empty = new([], [], 0);

    public bool IsEmpty => Tables.Count == 0 && Missing.Count == 0;
}

/// <summary>
/// Works out which tables a set of changes touched. A change's recorded tables are used when it
/// has them; an older change's script is read instead.
/// </summary>
public static class ChangedTableResolver
{
    public static ChangedTableSet Resolve(IEnumerable<ChangeRequest> changes, DatabaseModel current)
    {
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(current);

        // Exact keys, with a case-insensitive fallback: a case-sensitive database can hold both
        // dbo.A and dbo.a, while in a case-insensitive one a later rename may change only case.
        var present = current.Tables.Select(TableSelection.KeyOf).ToHashSet(StringComparer.Ordinal);
        var presentIgnoringCase = present.ToLookup(k => k, StringComparer.OrdinalIgnoreCase);
        var touched = new HashSet<string>(StringComparer.Ordinal);
        var missing = new List<string>();
        var fromScript = 0;

        foreach (var change in changes)
        {
            if (change.AffectedTableKeys is { } keys)
            {
                foreach (var key in keys)
                {
                    if (present.Contains(key))
                    {
                        touched.Add(key);
                    }
                    else if (presentIgnoringCase[key].Any())
                    {
                        touched.UnionWith(presentIgnoringCase[key]);
                    }
                    else
                    {
                        missing.Add(key);
                    }
                }

                continue;
            }

            fromScript++;

            foreach (var reference in SqlScriptInspector.FindTableReferences(change.SqlText))
            {
                var matches = Match(current, reference);

                foreach (var table in matches)
                {
                    touched.Add(TableSelection.KeyOf(table));
                }

                // A rename's target may be a constraint or a procedure, so only a table the
                // script certainly changed is reported as gone.
                if (matches.Count == 0 && reference.IsDefinite)
                {
                    missing.Add(reference.Schema is null ? reference.Name : $"{reference.Schema}.{reference.Name}");
                }
            }
        }

        return new ChangedTableSet(
            [.. current.Tables.Where(t => touched.Contains(TableSelection.KeyOf(t)))],
            [.. missing
                .Where(m => !touched.Contains(m))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.OrdinalIgnoreCase)],
            fromScript);
    }

    /// <summary>
    /// The tables a name from a script can mean. An unqualified name means the <c>dbo</c> table
    /// when there is one; otherwise every table of that name, since the default schema of
    /// whoever ran the script is not known.
    /// </summary>
    private static List<TableModel> Match(DatabaseModel current, TableReference reference)
    {
        var named = current.Tables
            .Where(t => string.Equals(t.Name, reference.Name, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (reference.Schema is { } schema)
        {
            return [.. named.Where(t => string.Equals(t.Owner, schema, StringComparison.OrdinalIgnoreCase))];
        }

        var inDbo = named.Where(t => string.Equals(t.Owner, "dbo", StringComparison.OrdinalIgnoreCase)).ToList();

        return inDbo.Count > 0 ? inDbo : named;
    }
}
