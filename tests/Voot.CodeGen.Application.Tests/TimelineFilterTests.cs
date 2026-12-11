using Voot.CodeGen.Application.Services;
using Voot.CodeGen.Domain.Generation;

namespace Voot.CodeGen.Application.Tests;

public class TimelineFilterTests
{
    private static readonly DateTimeOffset Start = new(2026, 9, 1, 8, 0, 0, TimeSpan.Zero);

    private static TimelineEntry Change(int minute, ChangeRequestStatus status) => new(
        Start.AddMinutes(minute),
        new ChangeRequest
        {
            ProjectId = Guid.Empty,
            SubmittedByUserId = "u1",
            SqlText = "SELECT 1;",
            Status = status,
            SubmittedUtc = Start.AddMinutes(minute)
        },
        null);

    private static TimelineEntry Move(int minute) => new(
        Start.AddMinutes(minute),
        null,
        new ChangeDeployment
        {
            ChangeRequestId = Guid.Empty,
            ProjectId = Guid.Empty,
            Environment = DeploymentEnvironment.Production,
            Action = DeploymentAction.Marked,
            MarkedByUserId = "u1",
            MarkedUtc = Start.AddMinutes(minute)
        });

    [Fact]
    public void Sorts_each_entry_into_its_kind()
    {
        Assert.Equal(TimelineKinds.Changes, Change(0, ChangeRequestStatus.Applied).Kind);
        Assert.Equal(TimelineKinds.Changes, Change(0, ChangeRequestStatus.Pending).Kind);
        Assert.Equal(TimelineKinds.Failed, Change(0, ChangeRequestStatus.Failed).Kind);
        Assert.Equal(TimelineKinds.Moves, Move(0).Kind);
    }

    [Fact]
    public void Shows_only_the_chosen_kinds_in_order()
    {
        var entries = new[]
        {
            Move(5), Change(4, ChangeRequestStatus.Failed), Change(3, ChangeRequestStatus.Applied), Move(2)
        };

        Assert.Equal([Move(5).OccurredUtc, Move(2).OccurredUtc],
            TimelineFilter.Visible(entries, TimelineKinds.Moves).Select(e => e.OccurredUtc));

        Assert.Equal(3, TimelineFilter.Visible(entries, TimelineKinds.Moves | TimelineKinds.Failed).Count());
        Assert.Equal(4, TimelineFilter.Visible(entries, TimelineKinds.All).Count());
        Assert.Empty(TimelineFilter.Visible(entries, TimelineKinds.None));
    }

    [Fact]
    public void Shows_the_newest_entries_up_to_the_limit()
    {
        // As GetTimelineAsync returns them: each kind's newest, merged newest first.
        var entries = Enumerable.Range(0, 10).Select(i => Change(100 - i, ChangeRequestStatus.Applied))
            .Concat(Enumerable.Range(0, 3).Select(i => Change(50 - i, ChangeRequestStatus.Failed)))
            .OrderByDescending(e => e.OccurredUtc)
            .ToList();

        var visible = TimelineFilter.Visible(entries, TimelineKinds.All, take: 4).ToList();

        Assert.Equal(4, visible.Count);
        Assert.All(visible, e => Assert.Equal(TimelineKinds.Changes, e.Kind));

        // With the newer kind switched off, the older failures are all there to show.
        Assert.Equal(3, TimelineFilter.Visible(entries, TimelineKinds.Failed, take: 4).Count());
    }

    [Theory]
    [InlineData(null, TimelineKinds.All)]
    [InlineData("", TimelineKinds.All)]
    [InlineData("changes", TimelineKinds.Changes)]
    [InlineData("failed,moves", TimelineKinds.Failed | TimelineKinds.Moves)]
    [InlineData(" Changes , FAILED ", TimelineKinds.Changes | TimelineKinds.Failed)]
    [InlineData("none", TimelineKinds.None)]
    [InlineData("nonsense", TimelineKinds.All)]
    [InlineData("moves,nonsense", TimelineKinds.Moves)]
    public void Reads_the_kinds_from_the_address(string? value, TimelineKinds expected) =>
        Assert.Equal(expected, TimelineFilter.Parse(value));

    [Theory]
    [InlineData(TimelineKinds.All, null)]
    [InlineData(TimelineKinds.None, "none")]
    [InlineData(TimelineKinds.Changes, "changes")]
    [InlineData(TimelineKinds.Moves | TimelineKinds.Changes, "changes,moves")]
    public void Writes_the_kinds_for_the_address(TimelineKinds kinds, string? expected) =>
        Assert.Equal(expected, TimelineFilter.Format(kinds));

    [Fact]
    public void Every_choice_survives_a_round_trip()
    {
        for (var kinds = TimelineKinds.None; kinds <= TimelineKinds.All; kinds++)
        {
            Assert.Equal(kinds, TimelineFilter.Parse(TimelineFilter.Format(kinds)));
        }
    }

    [Fact]
    public void Names_a_single_kind_only()
    {
        Assert.Equal("failed", TimelineFilter.Token(TimelineKinds.Failed));
        Assert.Throws<ArgumentOutOfRangeException>(() => TimelineFilter.Token(TimelineKinds.All));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("  ", null)]
    [InlineData("all", "all")]
    [InlineData("ALL", "all")]
    [InlineData("changes,failed,moves", "all")]
    [InlineData("moves,changes", "changes,moves")]
    [InlineData("none", "none")]
    [InlineData("nonsense", "all")]
    public void Carries_a_named_choice_forward_and_leaves_no_choice_out(string? value, string? expected) =>
        Assert.Equal(expected, TimelineFilter.Carry(value));

    [Fact]
    public void Reads_all_as_every_kind() =>
        Assert.Equal(TimelineKinds.All, TimelineFilter.Parse(TimelineFilter.EveryKind));
}
