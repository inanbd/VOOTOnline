namespace Voot.CodeGen.Domain.Generation;

/// <summary>
/// The environments a schema change is tracked against after it is applied. The numbers are
/// stored in the move history, so they never change; <see cref="DeploymentEnvironments.All"/>
/// gives the order they are shown in.
/// </summary>
public enum DeploymentEnvironment
{
    Development = 0,
    Production = 1,
    Local = 2
}

/// <summary>Whether a mark recorded a change moving into an environment, or being taken back out.</summary>
public enum DeploymentAction
{
    Marked = 0,
    Unmarked = 1
}

/// <summary>The environments in the order a change travels through them, and how they are named.</summary>
public static class DeploymentEnvironments
{
    /// <summary>Every environment, in the order a change usually reaches them.</summary>
    public static IReadOnlyList<DeploymentEnvironment> All { get; } =
    [
        DeploymentEnvironment.Local,
        DeploymentEnvironment.Development,
        DeploymentEnvironment.Production
    ];

    /// <summary>True for a value that names one of the environments.</summary>
    public static bool IsKnown(DeploymentEnvironment environment) => All.Contains(environment);

    /// <summary>The environment's name in a sentence: local, development or production.</summary>
    public static string Name(DeploymentEnvironment environment) => environment switch
    {
        DeploymentEnvironment.Local => "local",
        DeploymentEnvironment.Development => "development",
        DeploymentEnvironment.Production => "production",
        _ => throw Unknown(environment)
    };

    /// <summary>The environment's short label on buttons and checkboxes: Local, Dev or Production.</summary>
    public static string ShortName(DeploymentEnvironment environment) => environment switch
    {
        DeploymentEnvironment.Local => "Local",
        DeploymentEnvironment.Development => "Dev",
        DeploymentEnvironment.Production => "Production",
        _ => throw Unknown(environment)
    };

    private static ArgumentOutOfRangeException Unknown(DeploymentEnvironment environment) =>
        new(nameof(environment), environment, "Not a known deployment environment.");
}
