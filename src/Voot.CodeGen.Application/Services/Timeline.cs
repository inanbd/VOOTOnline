using Voot.CodeGen.Domain.Generation;

namespace Voot.CodeGen.Application.Services;

/// <summary>What the timeline can show. Any combination can be switched on.</summary>
[Flags]
public enum TimelineKinds
{
    None = 0,

    /// <summary>SQL changes that applied, or are still waiting to run.</summary>
    Changes = 1,

    /// <summary>SQL changes that failed.</summary>
    Failed = 2,

    /// <summary>Changes marked into, or taken back out of, local, development or production.</summary>
    Moves = 4,

    All = Changes | Failed | Moves
}

/// <summary>
/// One moment on the project timeline: either a SQL change or a deployment move. Exactly one
/// of the two is set.
/// </summary>
public sealed record TimelineEntry(
    DateTimeOffset OccurredUtc,
    ChangeRequest? Change,
    ChangeDeployment? Deployment)
{
    public bool IsChange => Change is not null;

    /// <summary>
    /// For a change, its trackers as the viewer sees them: local is their own mark. Null for a
    /// move.
    /// </summary>
    public ChangeTrackers? Trackers { get; init; }

    /// <summary>Which of the timeline's kinds this entry belongs to.</summary>
    public TimelineKinds Kind => Change switch
    {
        null => TimelineKinds.Moves,
        { Status: ChangeRequestStatus.Failed } => TimelineKinds.Failed,
        _ => TimelineKinds.Changes
    };
}

/// <summary>
/// Which timeline entries are shown for a choice of kinds, and how that choice is written in
/// the page's address. Pure, so the windowing can be tested.
/// </summary>
public static class TimelineFilter
{
    /// <summary>How many entries the timeline shows at most.</summary>
    public const int DefaultTake = 40;

    /// <summary>
    /// Every kind, chosen on purpose. The address leaves the filter out when nothing has been
    /// chosen, so the browser's remembered choice can apply; this keeps a deliberate "show
    /// everything" from being mistaken for that.
    /// </summary>
    public const string EveryKind = "all";

    private static readonly (TimelineKinds Kind, string Token)[] Tokens =
    [
        (TimelineKinds.Changes, "changes"),
        (TimelineKinds.Failed, "failed"),
        (TimelineKinds.Moves, "moves")
    ];

    /// <summary>
    /// The newest <paramref name="take"/> entries of the chosen kinds, from entries ordered
    /// newest first. Given each kind's newest <paramref name="take"/>, as
    /// <c>GetTimelineAsync</c> returns, this is exactly the newest <paramref name="take"/> of
    /// those kinds overall.
    /// </summary>
    public static IEnumerable<TimelineEntry> Visible(
        IEnumerable<TimelineEntry> entries, TimelineKinds kinds, int take = DefaultTake)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return entries.Where(e => (kinds & e.Kind) != 0).Take(take);
    }

    /// <summary>
    /// Reads the kinds from the address, e.g. <c>changes,failed</c>. Missing, unreadable or
    /// <c>all</c> means every kind; <c>none</c> means none.
    /// </summary>
    public static TimelineKinds Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return TimelineKinds.All;
        }

        if (string.Equals(value.Trim(), "none", StringComparison.OrdinalIgnoreCase))
        {
            return TimelineKinds.None;
        }

        var kinds = TimelineKinds.None;

        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var (kind, token) in Tokens)
            {
                if (string.Equals(part, token, StringComparison.OrdinalIgnoreCase))
                {
                    kinds |= kind;
                }
            }
        }

        return kinds == TimelineKinds.None ? TimelineKinds.All : kinds;
    }

    /// <summary>The address form of a choice of kinds: null for every kind, <c>none</c> for none.</summary>
    public static string? Format(TimelineKinds kinds)
    {
        kinds &= TimelineKinds.All;

        if (kinds == TimelineKinds.All)
        {
            return null;
        }

        return kinds == TimelineKinds.None
            ? "none"
            : string.Join(",", Tokens.Where(t => kinds.HasFlag(t.Kind)).Select(t => t.Token));
    }

    /// <summary>
    /// The filter to carry forward in the address: null when the address named none, so the
    /// remembered choice can still apply, otherwise the choice it named, well formed. Every
    /// kind named explicitly stays <c>all</c>, so it is not taken for no choice at all.
    /// </summary>
    public static string? Carry(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : Format(Parse(value)) ?? EveryKind;

    /// <summary>The token a kind is written as in the address and in the page's markup.</summary>
    public static string Token(TimelineKinds kind) =>
        Tokens.FirstOrDefault(t => t.Kind == kind).Token
        ?? throw new ArgumentOutOfRangeException(nameof(kind), kind, "A single kind is required.");
}
