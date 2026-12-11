using Voot.CodeGen.Application.Models;
using Voot.CodeGen.Domain.Generation;

namespace Voot.CodeGen.Application.Tests;

public class PendingScriptBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 22, 10, 0, 0, TimeSpan.Zero);

    private static ChangeRequest Change(
        string sql, string? title = null, string? user = "admin", int day = 1, string? summary = null) => new()
        {
            ProjectId = Guid.NewGuid(),
            SubmittedByUserId = "u1",
            SubmittedByUserName = user,
            SqlText = sql,
            Title = title,
            StructureSummary = summary,
            Status = ChangeRequestStatus.Applied,
            SubmittedUtc = new DateTimeOffset(2026, 9, day, 8, 0, 0, TimeSpan.Zero),
            AppliedUtc = new DateTimeOffset(2026, 9, day, 8, 0, 0, TimeSpan.Zero)
        };

    [Fact]
    public void Says_so_plainly_when_nothing_is_outstanding()
    {
        var sql = PendingScriptBuilder.Build("Shop", DeploymentEnvironment.Production, [], Now);

        Assert.Contains("Nothing outstanding", sql, StringComparison.Ordinal);
        Assert.Contains("production", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Names_the_environment_project_and_count()
    {
        var sql = PendingScriptBuilder.Build(
            "Shop", DeploymentEnvironment.Development, [Change("SELECT 1;"), Change("SELECT 2;")], Now);

        Assert.Contains("Pending for development: 2 changes", sql, StringComparison.Ordinal);
        Assert.Contains("-- Project: Shop", sql, StringComparison.Ordinal);
        Assert.Contains("2026-09-22 10:00:00 UTC", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Keeps_names_and_titles_inside_their_comment_lines()
    {
        var sql = PendingScriptBuilder.Build(
            "Shop\nDROP TABLE a", DeploymentEnvironment.Production,
            [Change("SELECT 1;", title: "Fix\r\nDROP TABLE b", user: "x\u2028DROP TABLE c", summary: "+1\nDROP TABLE d")], Now);

        Assert.DoesNotContain(
            sql.Split('\n', '\r', '\u2028'),
            line => line.TrimStart().StartsWith("DROP TABLE", StringComparison.Ordinal));
        Assert.Contains("-- Fix  DROP TABLE b", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Uses_the_singular_for_one_change()
    {
        var sql = PendingScriptBuilder.Build("Shop", DeploymentEnvironment.Production, [Change("SELECT 1;")], Now);

        Assert.Contains("1 change\n", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Keeps_the_order_it_was_given()
    {
        var sql = PendingScriptBuilder.Build(
            "Shop",
            DeploymentEnvironment.Production,
            [Change("ALTER TABLE A ADD X int;", day: 1), Change("ALTER TABLE A ADD Y int;", day: 2)],
            Now);

        Assert.True(
            sql.IndexOf("ADD X", StringComparison.Ordinal) < sql.IndexOf("ADD Y", StringComparison.Ordinal),
            "the earlier change must come first so the script replays correctly");
    }

    [Fact]
    public void Heads_each_change_with_its_origin()
    {
        var sql = PendingScriptBuilder.Build(
            "Shop",
            DeploymentEnvironment.Production,
            [Change("SELECT 1;", title: "Add loyalty points", user: "kaizar", summary: "+1 column")],
            Now);

        Assert.Contains("-- Add loyalty points", sql, StringComparison.Ordinal);
        Assert.Contains("by kaizar", sql, StringComparison.Ordinal);
        Assert.Contains("-- +1 column", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void Separates_changes_with_a_batch_terminator()
    {
        // Without a GO between them, a CREATE PROCEDURE in one script would swallow the next.
        var sql = PendingScriptBuilder.Build(
            "Shop", DeploymentEnvironment.Production, [Change("SELECT 1;"), Change("SELECT 2;")], Now);

        Assert.Equal(2, sql.Split("\nGO\n").Length - 1);
    }

    [Fact]
    public void Does_not_add_a_second_GO_when_the_script_already_ends_with_one()
    {
        var sql = PendingScriptBuilder.Build(
            "Shop", DeploymentEnvironment.Production, [Change("SELECT 1;\nGO")], Now);

        Assert.DoesNotContain("GO\nGO", sql, StringComparison.Ordinal);
    }
}

public class ChangeRequestTrackerTests
{
    private static ChangeRequest Applied() => new()
    {
        ProjectId = Guid.NewGuid(),
        SubmittedByUserId = "u1",
        SqlText = "SELECT 1;",
        Status = ChangeRequestStatus.Applied
    };

    [Fact]
    public void An_applied_change_is_pending_for_both_environments_until_marked()
    {
        var change = Applied();

        Assert.True(change.IsPendingFor(DeploymentEnvironment.Development));
        Assert.True(change.IsPendingFor(DeploymentEnvironment.Production));
    }

    [Fact]
    public void Marking_one_environment_leaves_the_other_outstanding()
    {
        var change = Applied();
        change.DeployedToDevUtc = DateTimeOffset.UtcNow;
        change.DeployedToDevByUserName = "admin";

        Assert.True(change.IsDeployedTo(DeploymentEnvironment.Development));
        Assert.False(change.IsPendingFor(DeploymentEnvironment.Development));
        Assert.Equal("admin", change.DeployedBy(DeploymentEnvironment.Development));

        Assert.False(change.IsDeployedTo(DeploymentEnvironment.Production));
        Assert.True(change.IsPendingFor(DeploymentEnvironment.Production));
    }

    [Fact]
    public void A_failed_change_is_never_pending_because_it_never_ran()
    {
        var change = Applied();
        change.Status = ChangeRequestStatus.Failed;

        Assert.False(change.IsPendingFor(DeploymentEnvironment.Development));
        Assert.False(change.IsPendingFor(DeploymentEnvironment.Production));
    }
}

public class LocalTrackingTests
{
    private static ChangeRequest Applied() => new()
    {
        ProjectId = Guid.NewGuid(),
        SubmittedByUserId = "u1",
        SqlText = "SELECT 1;",
        Status = ChangeRequestStatus.Applied
    };

    private static LocalDeployment MarkBy(ChangeRequest change, string userId, string userName) => new()
    {
        ChangeRequestId = change.Id,
        UserId = userId,
        UserName = userName,
        DeployedUtc = new DateTimeOffset(2026, 12, 1, 9, 30, 0, TimeSpan.Zero)
    };

    [Fact]
    public void Local_is_outstanding_for_a_viewer_who_has_not_marked_it()
    {
        var trackers = new ChangeTrackers(Applied(), Local: null);

        Assert.False(trackers.IsDeployedTo(DeploymentEnvironment.Local));
        Assert.True(trackers.IsPendingFor(DeploymentEnvironment.Local));
        Assert.Null(trackers.DeployedUtc(DeploymentEnvironment.Local));
    }

    [Fact]
    public void Local_follows_the_viewers_own_mark_and_leaves_the_shared_ones_alone()
    {
        var change = Applied();
        var trackers = new ChangeTrackers(change, MarkBy(change, "u2", "dana"));

        Assert.True(trackers.IsDeployedTo(DeploymentEnvironment.Local));
        Assert.False(trackers.IsPendingFor(DeploymentEnvironment.Local));
        Assert.Equal("dana", trackers.DeployedBy(DeploymentEnvironment.Local));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 9, 30, 0, TimeSpan.Zero), trackers.DeployedUtc(DeploymentEnvironment.Local));

        // Marking local says nothing about development or production.
        Assert.True(trackers.IsPendingFor(DeploymentEnvironment.Development));
        Assert.True(trackers.IsPendingFor(DeploymentEnvironment.Production));
    }

    [Fact]
    public void Shared_environments_come_from_the_change_whoever_is_looking()
    {
        var change = Applied();
        change.DeployedToProductionUtc = DateTimeOffset.UtcNow;
        change.DeployedToProductionByUserName = "admin";

        var mine = new ChangeTrackers(change, null);
        var theirs = new ChangeTrackers(change, MarkBy(change, "u2", "dana"));

        Assert.True(mine.IsDeployedTo(DeploymentEnvironment.Production));
        Assert.True(theirs.IsDeployedTo(DeploymentEnvironment.Production));
        Assert.Equal("admin", mine.DeployedBy(DeploymentEnvironment.Production));
    }

    [Fact]
    public void A_failed_change_is_never_pending_locally_either()
    {
        var change = Applied();
        change.Status = ChangeRequestStatus.Failed;

        Assert.False(new ChangeTrackers(change, null).IsPendingFor(DeploymentEnvironment.Local));
    }

    [Fact]
    public void The_change_itself_refuses_to_answer_for_local()
    {
        // Local has an answer per user only; asking the change would silently mean "nobody".
        var change = Applied();

        Assert.Throws<ArgumentOutOfRangeException>(() => change.IsDeployedTo(DeploymentEnvironment.Local));
        Assert.Throws<ArgumentOutOfRangeException>(() => change.DeployedUtc(DeploymentEnvironment.Local));
        Assert.Throws<ArgumentOutOfRangeException>(() => change.DeployedBy(DeploymentEnvironment.Local));
    }

    [Fact]
    public void Lists_local_first_then_development_then_production()
    {
        Assert.Equal(
            [DeploymentEnvironment.Local, DeploymentEnvironment.Development, DeploymentEnvironment.Production],
            DeploymentEnvironments.All);

        Assert.Equal(["local", "development", "production"], DeploymentEnvironments.All.Select(DeploymentEnvironments.Name));
        Assert.Equal(["Local", "Dev", "Production"], DeploymentEnvironments.All.Select(DeploymentEnvironments.ShortName));
    }

    [Fact]
    public void An_unknown_environment_number_is_not_known()
    {
        var unknown = (DeploymentEnvironment)7;

        Assert.False(DeploymentEnvironments.IsKnown(unknown));
        Assert.Throws<ArgumentOutOfRangeException>(() => DeploymentEnvironments.Name(unknown));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChangeTrackers(Applied(), null).IsDeployedTo(unknown));
    }

    [Fact]
    public void A_pending_script_for_local_says_so()
    {
        var script = PendingScriptBuilder.Build("Shop", DeploymentEnvironment.Local, [Applied()], DateTimeOffset.UtcNow);

        Assert.Contains("-- Pending for local: 1 change", script, StringComparison.Ordinal);
    }
}
