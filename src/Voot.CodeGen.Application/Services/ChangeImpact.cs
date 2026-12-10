using Voot.CodeGen.Domain.Schema;
using Voot.CodeGen.Generation;

namespace Voot.CodeGen.Application.Services;

/// <summary>
/// Works out which tables a change touched, from the schema before and after it ran. Pure, so
/// what gets recorded against a change can be tested without a database.
/// </summary>
public static class ChangeImpact
{
    /// <summary>
    /// Keys (<c>owner.name</c>) of the tables the change added, dropped, or altered in a way that
    /// changes their generated code — columns, primary key or foreign keys — in schema order,
    /// with dropped tables last. Index-only and data-only changes touch nothing.
    /// </summary>
    public static IReadOnlyList<string> TouchedTableKeys(DatabaseModel before, DatabaseModel after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var changed = GenerationScopePlanner.ChangedTableKeys(before, after);
        var dropped = SchemaComparer.Compare(before, after).RemovedTables;

        return
        [
            .. after.Tables.Select(TableSelection.KeyOf).Where(changed.Contains),
            .. dropped.Select(TableSelection.KeyOf)
        ];
    }
}
