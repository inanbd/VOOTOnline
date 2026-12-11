using System.Text.Json;

namespace Voot.CodeGen.Domain.Generation;

/// <summary>
/// A SQL table change submitted against a project. The script is executed against the
/// project's own database; the text is retained permanently as the audit record.
/// </summary>
public sealed class ChangeRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public required Guid ProjectId { get; set; }

    public required string SubmittedByUserId { get; set; }

    public string? SubmittedByUserName { get; set; }

    /// <summary>The raw script as typed by the user, including any <c>GO</c> batch separators.</summary>
    public required string SqlText { get; set; }

    /// <summary>Optional note explaining the change.</summary>
    public string? Title { get; set; }

    public ChangeRequestStatus Status { get; set; } = ChangeRequestStatus.Pending;

    public DateTimeOffset SubmittedUtc { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? AppliedUtc { get; set; }

    /// <summary>Number of <c>GO</c>-delimited batches that executed successfully.</summary>
    public int BatchesExecuted { get; set; }

    public int RowsAffected { get; set; }

    public string? ErrorMessage { get; set; }

    /// <summary>SQL Server error number, when the failure came from the server.</summary>
    public int? ErrorNumber { get; set; }

    public int? ErrorLineNumber { get; set; }

    /// <summary>
    /// What the change did to the schema, e.g. <c>+1 table, +2 columns</c>. Recorded when the
    /// change is applied so the history says what happened without keeping a second snapshot.
    /// Null for changes applied before this was captured.
    /// </summary>
    public string? StructureSummary { get; set; }

    /// <summary>
    /// The tables the change added, altered or dropped, as a JSON array of schema-qualified keys
    /// (<c>owner.name</c>). JSON keeps every key exact, including names with leading or trailing
    /// spaces or line breaks. Recorded when the change is applied, from a comparison of the
    /// schema before and after. Null when it was not recorded — changes applied before this was
    /// captured — and an empty array when the change touched no table.
    /// </summary>
    public string? AffectedTables { get; set; }

    /// <summary>
    /// The recorded table keys, or null when none were recorded or the stored value cannot be
    /// read; callers then fall back to reading the script.
    /// </summary>
    public IReadOnlyList<string>? AffectedTableKeys
    {
        get
        {
            if (AffectedTables is null)
            {
                return null;
            }

            try
            {
                return JsonSerializer.Deserialize<string[]>(AffectedTables) is { } keys
                    ? [.. keys.Where(k => !string.IsNullOrEmpty(k))]
                    : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    /// <summary>Records the table keys the change touched; an empty sequence records "none".</summary>
    public void SetAffectedTables(IEnumerable<string> tableKeys)
    {
        ArgumentNullException.ThrowIfNull(tableKeys);

        // Exact comparison: a case-sensitive database can hold both dbo.A and dbo.a.
        AffectedTables = JsonSerializer.Serialize(tableKeys
            .Where(k => !string.IsNullOrEmpty(k))
            .Distinct(StringComparer.Ordinal)
            .ToArray());
    }

    // ---- deployment trackers ----
    // Set when someone marks the change as having reached that environment. Null means it is
    // still outstanding there. Only an applied change can be marked: a failed script never ran,
    // so replaying it elsewhere would be wrong. Development and production are shared, so they
    // live here; local is each user's own database, so it is tracked per user in
    // LocalDeployment, and ChangeTrackers puts the two together for whoever is looking.

    public DateTimeOffset? DeployedToDevUtc { get; set; }

    public string? DeployedToDevByUserName { get; set; }

    public DateTimeOffset? DeployedToProductionUtc { get; set; }

    public string? DeployedToProductionByUserName { get; set; }

    public bool IsAppliedSuccessfully => Status == ChangeRequestStatus.Applied;

    /// <summary>True when the change has been marked as reaching the given environment.</summary>
    public bool IsDeployedTo(DeploymentEnvironment environment) => environment switch
    {
        DeploymentEnvironment.Development => DeployedToDevUtc is not null,
        DeploymentEnvironment.Production => DeployedToProductionUtc is not null,
        _ => throw NotShared(environment)
    };

    /// <summary>When the change was marked into the environment, or null if it has not been.</summary>
    public DateTimeOffset? DeployedUtc(DeploymentEnvironment environment) => environment switch
    {
        DeploymentEnvironment.Development => DeployedToDevUtc,
        DeploymentEnvironment.Production => DeployedToProductionUtc,
        _ => throw NotShared(environment)
    };

    public string? DeployedBy(DeploymentEnvironment environment) => environment switch
    {
        DeploymentEnvironment.Development => DeployedToDevByUserName,
        DeploymentEnvironment.Production => DeployedToProductionByUserName,
        _ => throw NotShared(environment)
    };

    /// <summary>
    /// True when the change has run here and still needs moving to the given environment.
    /// </summary>
    public bool IsPendingFor(DeploymentEnvironment environment) =>
        IsAppliedSuccessfully && !IsDeployedTo(environment);

    /// <summary>
    /// Local has no single answer on the change itself: each user marks their own. Asking here
    /// is a mistake, so it fails loudly instead of answering for nobody.
    /// </summary>
    private static ArgumentOutOfRangeException NotShared(DeploymentEnvironment environment) =>
        new(nameof(environment), environment, environment == DeploymentEnvironment.Local
            ? "Local is tracked per user; use ChangeTrackers."
            : "Not a known deployment environment.");
}
