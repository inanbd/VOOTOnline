namespace Voot.CodeGen.Domain.Generation;

/// <summary>
/// One user's mark that a change has reached their own local database. Local is per user:
/// a change one developer has run locally is still outstanding for everyone else.
/// </summary>
public sealed class LocalDeployment
{
    public required Guid ChangeRequestId { get; set; }

    public required string UserId { get; set; }

    public string? UserName { get; set; }

    public DateTimeOffset DeployedUtc { get; set; }
}

/// <summary>
/// A change's trackers as one user sees them: development and production as recorded on the
/// change for everyone, and local as that user marked it.
/// </summary>
/// <param name="Change">The change.</param>
/// <param name="Local">The viewer's local mark, or null when they have not marked it.</param>
public sealed record ChangeTrackers(ChangeRequest Change, LocalDeployment? Local)
{
    public bool IsDeployedTo(DeploymentEnvironment environment) =>
        environment == DeploymentEnvironment.Local ? Local is not null : Change.IsDeployedTo(environment);

    public DateTimeOffset? DeployedUtc(DeploymentEnvironment environment) =>
        environment == DeploymentEnvironment.Local ? Local?.DeployedUtc : Change.DeployedUtc(environment);

    public string? DeployedBy(DeploymentEnvironment environment) =>
        environment == DeploymentEnvironment.Local ? Local?.UserName : Change.DeployedBy(environment);

    /// <summary>True when the change has run here and still needs moving to the environment.</summary>
    public bool IsPendingFor(DeploymentEnvironment environment) =>
        Change.IsAppliedSuccessfully && !IsDeployedTo(environment);
}
