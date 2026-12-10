using Voot.CodeGen.Application.Abstractions;
using Voot.CodeGen.Application.Models;
using Voot.CodeGen.Domain.Common;
using Voot.CodeGen.Domain.Generation;
using Voot.CodeGen.Domain.Schema;

namespace Voot.CodeGen.Application.Services;

/// <summary>
/// Tracks which applied schema changes have reached development and production, and keeps the
/// history of every move.
/// </summary>
public sealed class DeploymentTrackingService(
    IGenerationRepository repository,
    ProjectAccessService access,
    ICurrentUser currentUser,
    IClock clock)
{
    /// <summary>Marks a single change as reaching an environment, or takes it back out.</summary>
    public async Task SetAsync(
        Guid projectId,
        Guid changeRequestId,
        DeploymentEnvironment environment,
        bool deployed,
        CancellationToken cancellationToken = default)
    {
        await access.RequireAccessAsync(projectId, cancellationToken);

        var change = await repository.GetChangeRequestAsync(changeRequestId, cancellationToken)
            ?? throw new NotFoundException("Change");

        // Guard against a change id from another project being passed in.
        if (change.ProjectId != projectId)
        {
            throw new NotFoundException("Change");
        }

        if (deployed && !change.IsAppliedSuccessfully)
        {
            throw new DomainException(
                "Only a change that applied successfully can be marked as deployed; this one never ran.");
        }

        // Already in the requested state, so there is nothing to record.
        if (change.IsDeployedTo(environment) == deployed)
        {
            return;
        }

        await repository.SetDeploymentAsync(
            changeRequestId, environment, deployed,
            currentUser.UserId!, currentUser.UserName, clock.UtcNow, cancellationToken);
    }

    /// <summary>
    /// Marks every change still outstanding for the environment. Returns how many were marked.
    /// </summary>
    public async Task<int> MarkAllPendingAsync(
        Guid projectId, DeploymentEnvironment environment, CancellationToken cancellationToken = default)
    {
        await access.RequireAccessAsync(projectId, cancellationToken);

        var pending = await repository.GetPendingChangesAsync(projectId, environment, cancellationToken);
        var now = clock.UtcNow;

        foreach (var change in pending)
        {
            // Marked one at a time so each move gets its own log entry, as a single bulk update
            // would lose the per-change history.
            await repository.SetDeploymentAsync(
                change.Id, environment, deployed: true,
                currentUser.UserId!, currentUser.UserName, now, cancellationToken);
        }

        return pending.Count;
    }

    /// <summary>The combined script for everything still outstanding in an environment.</summary>
    /// <param name="currentSchema">
    /// The project's database as it is now. When given, the script also comes in a version with
    /// the stored procedures of the tables the pending changes touched appended.
    /// </param>
    public async Task<PendingScript> GetPendingScriptAsync(
        Guid projectId,
        DeploymentEnvironment environment,
        DatabaseModel? currentSchema = null,
        CancellationToken cancellationToken = default)
    {
        var project = await access.RequireAccessAsync(projectId, cancellationToken);
        var pending = await repository.GetPendingChangesAsync(projectId, environment, cancellationToken);
        var sql = PendingScriptBuilder.Build(project.Name, environment, pending, clock.UtcNow);

        var procedures = currentSchema is null || pending.Count == 0
            ? null
            : PendingScriptBuilder.BuildProcedureSection(
                ChangedTableResolver.Resolve(pending, currentSchema), currentSchema, project.Settings);

        return new PendingScript(environment, pending.Count, sql)
        {
            SqlWithProcedures = procedures is null ? null : sql + procedures.Sql,
            ProcedureTables = procedures?.Tables ?? []
        };
    }

    /// <summary>
    /// SQL changes, failed changes and deployment moves merged into one newest-first sequence,
    /// for the timeline. Each kind is read up to <paramref name="take"/> on its own, so whichever
    /// kinds the timeline shows, the latest <paramref name="take"/> of them are all here; see
    /// <see cref="TimelineFilter.Visible"/>.
    /// </summary>
    public async Task<IReadOnlyList<TimelineEntry>> GetTimelineAsync(
        Guid projectId, int take = TimelineFilter.DefaultTake, CancellationToken cancellationToken = default)
    {
        await access.RequireAccessAsync(projectId, cancellationToken);

        var changes = await repository.GetChangeRequestsByOutcomeAsync(projectId, failed: false, take, cancellationToken);
        var failures = await repository.GetChangeRequestsByOutcomeAsync(projectId, failed: true, take, cancellationToken);
        var moves = await repository.GetDeploymentLogAsync(projectId, take, cancellationToken);

        var entries = new List<TimelineEntry>(changes.Count + failures.Count + moves.Count);

        entries.AddRange(changes.Concat(failures).Select(c => new TimelineEntry(c.SubmittedUtc, c, null)));
        entries.AddRange(moves.Select(m => new TimelineEntry(m.MarkedUtc, null, m)));

        return [.. entries.OrderByDescending(e => e.OccurredUtc)];
    }
}

/// <summary>A combined script plus how many changes went into it.</summary>
public sealed record PendingScript(DeploymentEnvironment Environment, int Count, string Sql)
{
    public bool IsEmpty => Count == 0;

    /// <summary>
    /// The script with the touched tables' stored procedures appended, or null when no pending
    /// change touched a table that has procedures.
    /// </summary>
    public string? SqlWithProcedures { get; init; }

    /// <summary>Qualified names of the tables whose procedures <see cref="SqlWithProcedures"/> appends.</summary>
    public IReadOnlyList<string> ProcedureTables { get; init; } = [];

    public bool CanAppendProcedures => SqlWithProcedures is not null;
}
