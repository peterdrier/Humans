using AwesomeAssertions;
using Humans.Tasks.Data;
using Humans.Tasks.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NSubstitute;
using static Humans.Tasks.Tests.TaskTestKit;

namespace Humans.Tasks.Tests;

public sealed class TaskGdprTests
{
    private readonly TaskTestKit _kit = new();
    private readonly Guid _person = Guid.NewGuid();

    [HumansFact]
    public async Task Export_ListsThePersonsAssignmentsAndRequestsOnly()
    {
        var mine = await _kit.CreateAsync(Input(title: "Mine"));
        var asked = await _kit.CreateAsync(Input(title: "Asked"));
        var other = await _kit.CreateAsync(Input(title: "Other"));
        await _kit.Service.AssignAsync(mine.Id, _person, _kit.Actor);
        _kit.Repository.Seed(new TaskAssignment { Id = Guid.NewGuid(), TaskItemId = asked.Id, UserId = _person, State = TaskAssignmentState.Requested });
        await _kit.Service.AssignAsync(other.Id, Guid.NewGuid(), _kit.Actor);

        var slices = await _kit.Service.ContributeForUserAsync(_person, CancellationToken.None);

        var slice = slices.Should().ContainSingle().Which;
        slice.SectionName.Should().Be("Tasks");
        slice.Data.Should().BeAssignableTo<System.Collections.IEnumerable>()
            .Which.Cast<object>().Should().HaveCount(2);
        _kit.Service.ErasureDeclaration.Should().ContainKey("Tasks");
    }

    [HumansFact]
    public async Task Export_OmitsDeclinedRequests()
    {
        var plain = await _kit.CreateAsync(Input(title: "Plain", slots: 2));
        var gated = await _kit.CreateAsync(Input(title: "Gated", slots: 2, needsApproval: true));
        var declined = await _kit.CreateAsync(Input(title: "Declined", slots: 2, needsApproval: true));
        foreach (var id in new[] { plain.Id, gated.Id, declined.Id })
            await _kit.Service.ClaimAsync(id, _person);
        await _kit.Service.DeclineRequestAsync(declined.Id, _person, "secret decline reason", _kit.Actor);

        var data = (await _kit.Service.ContributeForUserAsync(_person, CancellationToken.None)).Single().Data;

        var text = System.Text.Json.JsonSerializer.Serialize(data);
        text.Should().Contain("Plain").And.Contain("Confirmed").And.Contain("Gated").And.Contain("Requested");
        text.Should().NotContain("Declined").And.NotContain("secret decline reason");
        (await _kit.Service.GetTaskAsync(declined.Id))!.ApprovalReason.Should().BeNull("no field holds a decline reason");
    }

    [HumansFact]
    public async Task Erasure_RemovesEveryClaimRow()
    {
        var plain = await _kit.CreateAsync(Input(slots: 2));
        var gated = await _kit.CreateAsync(Input(slots: 2, needsApproval: true));
        await _kit.Service.ClaimAsync(plain.Id, _person);
        await _kit.Service.ClaimAsync(gated.Id, _person);

        await _kit.Service.EraseForUserAsync(_person, CancellationToken.None);

        (await _kit.Service.GetTaskAsync(plain.Id))!.Assignments.Should().BeEmpty();
        (await _kit.Service.GetTaskAsync(gated.Id))!.Assignments.Should().BeEmpty();
        (await _kit.Service.ContributeForUserAsync(_person, CancellationToken.None)).Single().Data.Should().BeAssignableTo<System.Collections.IEnumerable>()
            .Which.Cast<object>().Should().BeEmpty();
    }

    [HumansFact]
    public async Task RequestChanges_TouchOnlyRequestRows()
    {
        var (repository, factory) = Repository();
        var task = Guid.NewGuid();
        var asked = Guid.NewGuid();
        var confirmed = Guid.NewGuid();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.TaskItems.Add(new TaskItem { Id = task, OwnerKind = "Team", OwnerId = Production, Title = "T" });
            db.TaskAssignments.AddRange(
                Row(task, asked, TaskAssignmentState.Requested),
                Row(task, confirmed, TaskAssignmentState.Confirmed));
            await db.SaveChangesAsync();
        }

        (await repository.ConfirmRequestAsync(task, confirmed)).Should().BeFalse("a confirmed place is not a request");
        (await repository.RemoveRequestAsync(task, confirmed)).Should().BeFalse();
        (await repository.RemoveRequestAsync(task, Guid.NewGuid())).Should().BeFalse();
        (await repository.ConfirmRequestAsync(task, asked)).Should().BeTrue();
        (await repository.ConfirmRequestAsync(task, asked)).Should().BeFalse("it is confirmed now");
        (await repository.RemoveRequestAsync(task, asked)).Should().BeFalse("it is confirmed now");

        await using var check = await factory.CreateDbContextAsync();
        (await check.TaskAssignments.ToListAsync()).Should().OnlyContain(r => r.State == TaskAssignmentState.Confirmed).And.HaveCount(2);

        var other = Guid.NewGuid();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.TaskAssignments.Add(Row(task, other, TaskAssignmentState.Requested));
            await db.SaveChangesAsync();
        }

        (await repository.RemoveRequestAsync(task, other)).Should().BeTrue();
        await using var after = await factory.CreateDbContextAsync();
        (await after.TaskAssignments.ToListAsync()).Should().HaveCount(2);
    }

    [HumansFact]
    public async Task Erasure_RemovesTheirPlacesAndLeavesTheFreeTextOnTheTask()
    {
        var task = await _kit.CreateAsync(Input(title: "Chainsaw work", description: "Needs a licence", needsApproval: true, reason: "chainsaw licence"));
        await _kit.Service.AssignAsync(task.Id, _person, _kit.Actor);
        await _kit.SetStatusAsync(task.Id, TaskItemStatus.Blocked, "waiting for the permit");

        await _kit.Service.EraseForUserAsync(_person, CancellationToken.None);
        await _kit.Service.EraseForUserAsync(_person, CancellationToken.None);

        var after = (await _kit.Service.GetTaskAsync(task.Id))!;
        after.Assignments.Should().BeEmpty();
        after.Description.Should().Be("Needs a licence");
        after.BlockedNote.Should().Be("waiting for the permit");
        after.ApprovalReason.Should().Be("chainsaw licence");
    }

    [HumansFact]
    public async Task Merge_MovesPlacesToTheSurvivor_AndConfirmedWinsWhereBothAreOnATask()
    {
        var (repository, factory) = Repository();
        var from = Guid.NewGuid();
        var to = Guid.NewGuid();
        var onlyFrom = Guid.NewGuid();
        var bothFromConfirmed = Guid.NewGuid();
        var bothToConfirmed = Guid.NewGuid();
        var bothRequested = Guid.NewGuid();
        await using (var db = await factory.CreateDbContextAsync())
        {
            foreach (var id in new[] { onlyFrom, bothFromConfirmed, bothToConfirmed, bothRequested })
                db.TaskItems.Add(new TaskItem { Id = id, OwnerKind = "Team", OwnerId = Production, Title = id.ToString() });
            db.TaskAssignments.AddRange(
                Row(onlyFrom, from, TaskAssignmentState.Requested),
                Row(bothFromConfirmed, from, TaskAssignmentState.Confirmed),
                Row(bothFromConfirmed, to, TaskAssignmentState.Requested),
                Row(bothToConfirmed, from, TaskAssignmentState.Requested),
                Row(bothToConfirmed, to, TaskAssignmentState.Confirmed),
                Row(bothRequested, from, TaskAssignmentState.Requested),
                Row(bothRequested, to, TaskAssignmentState.Requested));
            await db.SaveChangesAsync();
        }

        var moved = await repository.ReassignUserAsync(from, to);
        var again = await repository.ReassignUserAsync(from, to);

        moved.Should().Be(4);
        again.Should().Be(0);
        await using var check = await factory.CreateDbContextAsync();
        var rows = await check.TaskAssignments.ToListAsync();
        rows.Should().OnlyContain(r => r.UserId == to);
        rows.Should().HaveCount(4, because: "one row is kept per task");
        State(rows, onlyFrom).Should().Be(TaskAssignmentState.Requested);
        State(rows, bothFromConfirmed).Should().Be(TaskAssignmentState.Confirmed);
        State(rows, bothToConfirmed).Should().Be(TaskAssignmentState.Confirmed);
        State(rows, bothRequested).Should().Be(TaskAssignmentState.Requested);
    }

    [HumansFact]
    public async Task Merge_WritesAnAuditEntryForTheSurvivor()
    {
        var kit = new TaskTestKit();
        var repository = Substitute.For<ITaskRepository>();
        repository.ReassignUserAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(2);
        var service = new Humans.Tasks.Services.TaskService(
            repository, kit.Teams, kit.Settings, kit.Users, kit.Audit, kit.Caller, kit.Permissions, kit.SystemRoles, kit.Email, kit.Emails, new NodaTime.Testing.FakeClock(Instant.FromUtc(2027, 1, 1, 0, 0)),
            Substitute.For<Microsoft.Extensions.Localization.IStringLocalizer<TasksResource>>(), NullLogger<Humans.Tasks.Services.TaskService>.Instance);
        var to = Guid.NewGuid();

        await service.ReassignAsync(Guid.NewGuid(), to, kit.Actor, Instant.FromUtc(2027, 1, 1, 0, 0), CancellationToken.None);

        await kit.Audit.Received(1).LogAsync(
            TasksAuditActions.TaskAssigned, Arg.Any<string>(), to, Arg.Any<string>(), kit.Actor, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    private static TaskAssignmentState State(List<TaskAssignment> rows, Guid taskId) =>
        rows.Single(r => r.TaskItemId == taskId).State;

    private static TaskAssignment Row(Guid taskId, Guid userId, TaskAssignmentState state) =>
        new() { Id = Guid.NewGuid(), TaskItemId = taskId, UserId = userId, State = state };

    private static (TaskRepository Repository, IDbContextFactory<TasksDbContext> Factory) Repository()
    {
        var options = TestDbOptions.InMemory<TasksDbContext>();
        var factory = new TestDbContextFactory<TasksDbContext>(options);
        return (new TaskRepository(factory, NullLogger<TaskRepository>.Instance), factory);
    }
}
