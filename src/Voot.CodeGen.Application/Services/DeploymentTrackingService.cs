using Voot.CodeGen.Application.Abstractions;
using Voot.CodeGen.Application.Models;
using Voot.CodeGen.Domain.Common;
using Voot.CodeGen.Domain.Generation;
using Voot.CodeGen.Domain.Schema;

namespace Voot.CodeGen.Application.Services;

/// <summary>
/// Tracks which applied schema changes have reached local, development and production, and
/// keeps the history of every move. Development and production are shared by everyone on the
/// project; local is each user's own database, so whoever is signed in sees and marks only
/// their own.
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
        RequireKnown(environment);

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

        var userId = RequireUser();
        var local = environment == DeploymentEnvironment.Local
            ? await repository.GetLocalDeploymentAsync(changeRequestId, userId, cancellationToken)
            : null;

        // Already in the requested state, so there is nothing to record.
        if (new ChangeTrackers(change, local).IsDeployedTo(environment) == deployed)
        {
            return;
        }

        await repository.SetDeploymentAsync(
            changeRequestId, environment, deployed,
            userId, currentUser.UserName, clock.UtcNow, cancellationToken);
    }

    /// <summary>
    /// Marks every change still outstanding for the environment. Returns how many were marked:
    /// a change another request marked in the meantime is not counted, or logged, twice.
    /// </summary>
    public async Task<int> MarkAllPendingAsync(
        Guid projectId, DeploymentEnvironment environment, CancellationToken cancellationToken = default)
    {
        await access.RequireAccessAsync(projectId, cancellationToken);
        RequireKnown(environment);
        var userId = RequireUser();

        var pending = await repository.GetPendingChangesAsync(projectId, environment, userId, cancellationToken);
        var now = clock.UtcNow;
        var marked = 0;

        foreach (var change in pending)
        {
            // Marked one at a time so each move gets its own log entry, as a single bulk update
            // would lose the per-change history.
            if (await repository.SetDeploymentAsync(
                    change.Id, environment, deployed: true,
                    userId, currentUser.UserName, now, cancellationToken))
            {
                marked++;
            }
        }

        return marked;
    }

    /// <summary>The combined script for everything still outstanding in an environment.</summary>
    /// <param name="currentSchema">
    /// The project's database as it is now. When given, the script comes with a section of
    /// stored procedures for the tables the pending changes touched, ready to append.
    /// </param>
    public async Task<PendingScript> GetPendingScriptAsync(
        Guid projectId,
        DeploymentEnvironment environment,
        DatabaseModel? currentSchema = null,
        CancellationToken cancellationToken = default)
    {
        var project = await access.RequireAccessAsync(projectId, cancellationToken);
        RequireKnown(environment);

        var pending = await repository.GetPendingChangesAsync(
            projectId, environment, ViewerFor(environment), cancellationToken);
        var sql = PendingScriptBuilder.Build(project.Name, environment, pending, clock.UtcNow);

        var procedures = currentSchema is null || pending.Count == 0
            ? null
            : PendingScriptBuilder.BuildProcedureSection(
                ChangedTableResolver.Resolve(pending, currentSchema), currentSchema, project.Settings);

        return new PendingScript(environment, pending.Count, sql)
        {
            ProcedureSection = procedures?.Sql,
            ProcedureTables = procedures?.Tables ?? []
        };
    }

    /// <summary>Who is marking. Every page here needs a signed-in user, so none is a bug.</summary>
    private string RequireUser() =>
        string.IsNullOrEmpty(currentUser.UserId)
            ? throw new InvalidOperationException("Deployments are tracked for a signed-in user.")
            : currentUser.UserId;

    /// <summary>The viewer, needed only to answer for local, which is theirs alone.</summary>
    private string? ViewerFor(DeploymentEnvironment environment) =>
        environment == DeploymentEnvironment.Local ? RequireUser() : currentUser.UserId;

    /// <summary>
    /// A posted environment is a number, so anything can arrive; only a known one is acted on.
    /// </summary>
    private static void RequireKnown(DeploymentEnvironment environment)
    {
        if (!DeploymentEnvironments.IsKnown(environment))
        {
            throw new DomainException("That is not one of the project's environments.");
        }
    }

    /// <summary>
    /// SQL changes, failed changes and deployment moves merged into one newest-first sequence,
    /// for the timeline. Each kind is read up to <paramref name="take"/> on its own, so whichever
    /// kinds the timeline shows, the latest <paramref name="take"/> of them are all here; see
    /// <see cref="TimelineFilter.Visible"/>. Local is the viewer's: each change carries their own
    /// local mark, and the only local moves listed are theirs.
    /// </summary>
    public async Task<IReadOnlyList<TimelineEntry>> GetTimelineAsync(
        Guid projectId, int take = TimelineFilter.DefaultTake, CancellationToken cancellationToken = default)
    {
        await access.RequireAccessAsync(projectId, cancellationToken);
        var userId = RequireUser();

        var changes = await repository.GetChangeRequestsByOutcomeAsync(projectId, failed: false, take, cancellationToken);
        var failures = await repository.GetChangeRequestsByOutcomeAsync(projectId, failed: true, take, cancellationToken);
        var moves = await repository.GetDeploymentLogAsync(projectId, take, userId, cancellationToken);
        var local = (await repository.GetLocalDeploymentsAsync(projectId, userId, cancellationToken))
            .ToDictionary(l => l.ChangeRequestId);

        var entries = new List<TimelineEntry>(changes.Count + failures.Count + moves.Count);

        entries.AddRange(changes.Concat(failures).Select(c => new TimelineEntry(c.SubmittedUtc, c, null)
        {
            Trackers = new ChangeTrackers(c, local.GetValueOrDefault(c.Id))
        }));
        entries.AddRange(moves.Select(m => new TimelineEntry(m.MarkedUtc, null, m)));

        return [.. entries.OrderByDescending(e => e.OccurredUtc)];
    }
}

/// <summary>A combined script plus how many changes went into it.</summary>
public sealed record PendingScript(DeploymentEnvironment Environment, int Count, string Sql)
{
    public bool IsEmpty => Count == 0;

    /// <summary>
    /// The touched tables' stored procedures, to append to <see cref="Sql"/>; null when no
    /// pending change touched a table that has procedures. Kept apart from the script so the
    /// page carries the script only once.
    /// </summary>
    public string? ProcedureSection { get; init; }

    /// <summary>Qualified names of the tables whose procedures <see cref="ProcedureSection"/> holds.</summary>
    public IReadOnlyList<string> ProcedureTables { get; init; } = [];

    public bool CanAppendProcedures => ProcedureSection is not null;
}
