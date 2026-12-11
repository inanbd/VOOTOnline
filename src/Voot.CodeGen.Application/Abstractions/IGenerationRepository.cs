using Voot.CodeGen.Application.Models;
using Voot.CodeGen.Domain.Generation;

namespace Voot.CodeGen.Application.Abstractions;

/// <summary>
/// Persistence for the change and run history. Everything here is append-mostly: the audit
/// trail is the point, so rows are updated in place only to advance a run's status.
/// </summary>
public interface IGenerationRepository
{
    // ---- change requests ----

    Task AddChangeRequestAsync(ChangeRequest request, CancellationToken cancellationToken = default);

    Task UpdateChangeRequestAsync(ChangeRequest request, CancellationToken cancellationToken = default);

    Task<ChangeRequest?> GetChangeRequestAsync(Guid id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ChangeRequest>> GetChangeRequestsAsync(
        Guid projectId, int take = 50, CancellationToken cancellationToken = default);

    /// <summary>
    /// The latest changes of one outcome, newest first: those that failed, or those that did not
    /// (applied, or still waiting to run).
    /// </summary>
    Task<IReadOnlyList<ChangeRequest>> GetChangeRequestsByOutcomeAsync(
        Guid projectId, bool failed, int take, CancellationToken cancellationToken = default);

    /// <summary>
    /// Records a change moving into, or out of, an environment: updates the change's state and
    /// appends to the deployment log in one transaction. For local, the state is
    /// <paramref name="userId"/>'s own. When the change is already where it was asked to go,
    /// for instance because a second request got there first, nothing is written and the
    /// answer is false, so the log never records a move that did not happen.
    /// </summary>
    Task<bool> SetDeploymentAsync(
        Guid changeRequestId,
        DeploymentEnvironment environment,
        bool deployed,
        string userId,
        string? userName,
        DateTimeOffset markedUtc,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Applied changes that have not yet been marked as reaching the environment, oldest first.
    /// For local, "marked" means by <paramref name="viewerUserId"/>, which local requires.
    /// </summary>
    Task<IReadOnlyList<ChangeRequest>> GetPendingChangesAsync(
        Guid projectId,
        DeploymentEnvironment environment,
        string? viewerUserId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The history of deployment moves for a project, newest first. Local moves are
    /// <paramref name="viewerUserId"/>'s own only; nobody else's local database is their concern.
    /// </summary>
    Task<IReadOnlyList<ChangeDeployment>> GetDeploymentLogAsync(
        Guid projectId, int take, string? viewerUserId, CancellationToken cancellationToken = default);

    /// <summary>The changes of a project that a user has marked as reaching their local database.</summary>
    Task<IReadOnlyList<LocalDeployment>> GetLocalDeploymentsAsync(
        Guid projectId, string userId, CancellationToken cancellationToken = default);

    /// <summary>A user's local mark on one change, or null when they have not marked it.</summary>
    Task<LocalDeployment?> GetLocalDeploymentAsync(
        Guid changeRequestId, string userId, CancellationToken cancellationToken = default);

    // ---- runs ----

    Task AddRunAsync(GenerationRun run, CancellationToken cancellationToken = default);

    Task UpdateRunAsync(GenerationRun run, CancellationToken cancellationToken = default);

    Task<GenerationRun?> GetRunAsync(Guid id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GenerationRun>> GetRunsAsync(
        Guid projectId, int take = 50, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs left Queued or Running when the process stopped. Used at startup to fail them
    /// rather than leaving a spinner that never resolves.
    /// </summary>
    Task<IReadOnlyList<GenerationRun>> GetUnfinishedRunsAsync(CancellationToken cancellationToken = default);

    // ---- schema snapshots ----

    /// <summary>
    /// Saves the schema a successful run generated from, replacing the project's older snapshots.
    /// </summary>
    Task SaveSnapshotAsync(
        Guid runId, Guid projectId, SchemaSnapshot snapshot, CancellationToken cancellationToken = default);

    /// <summary>The snapshot of the project's latest successful run, or null if there is none.</summary>
    Task<SchemaSnapshot?> GetLatestSnapshotAsync(
        Guid projectId, Guid excludingRunId, CancellationToken cancellationToken = default);

    // ---- logs ----

    Task AddLogAsync(RunLogEntry entry, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RunLogEntry>> GetLogsAsync(Guid runId, CancellationToken cancellationToken = default);

    // ---- artifacts ----

    Task AddArtifactAsync(
        GeneratedArtifact artifact,
        IReadOnlyList<GeneratedFileEntry> files,
        CancellationToken cancellationToken = default);

    Task<GeneratedArtifact?> GetArtifactAsync(Guid id, CancellationToken cancellationToken = default);

    Task<GeneratedArtifact?> GetArtifactForRunAsync(Guid runId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GeneratedFileEntry>> GetArtifactFilesAsync(
        Guid artifactId, CancellationToken cancellationToken = default);

    Task MarkArtifactUnavailableAsync(Guid artifactId, CancellationToken cancellationToken = default);
}
