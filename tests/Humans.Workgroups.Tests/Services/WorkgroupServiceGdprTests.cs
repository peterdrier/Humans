using System.Text.Json;
using System.Text.Json.Serialization;
using AwesomeAssertions.Execution;
using AwesomeAssertions;
using Humans.Base.Constants;
using Humans.Notifications.Contracts;
using Humans.Workgroups.Domain;
using Humans.Workgroups.Services;
using Humans.Workgroups.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Humans.Workgroups.Tests.Services;

/// <summary>
/// The GDPR surface of design §18 and §20: export slice shape, erasure keeps content
/// while dropping attribution, and the account-merge fold re-points ids and collapses
/// duplicate current memberships.
/// </summary>
public sealed class WorkgroupServiceGdprTests : WorkgroupsTestHarness
{
    [HumansFact]
    public async Task Export_EachRowType_HasOneSlice()
    {
        var workgroup = await SeedWorkgroupAsync();
        var author = workgroup.Members.Single().UserId;
        var document = await AddDocumentAsync(workgroup.Id, WorkgroupDocumentStatus.Published, body: "Body");
        await AddLogEntryAsync(workgroup.Id, WorkgroupLogKind.Update, authorUserId: author);
        var comment = await AddCommentAsync(document.Id, authorUserId: author);
        var meeting = await AddMeetingAsync(workgroup.Id, Clock.GetCurrentInstant());
        document.CreatedByUserId = author;
        meeting.CreatedByUserId = author;
        workgroup.Members.Single().LeftAt = Clock.GetCurrentInstant();
        await Db.SaveChangesAsync();

        var slices = await NewService().ContributeForUserAsync(author, CancellationToken.None);

        slices.Select(s => s.SectionName).Should().BeEquivalentTo(
        [
            WorkgroupService.WorkgroupApplications,
            WorkgroupService.WorkgroupMemberships,
            WorkgroupService.WorkgroupLogEntries,
            WorkgroupService.WorkgroupMeetings,
            WorkgroupService.WorkgroupDocuments,
            WorkgroupService.WorkgroupComments
        ]);
        slices.Should().OnlyContain(s => s.Data != null);
        comment.AuthorUserId.Should().Be(author);

        // Match both download controllers' options: enum text, no NodaTime converter.
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter() }
        };
        var temporalFields = new (string Slice, string[] Instants, string? Date)[]
        {
            (WorkgroupService.WorkgroupApplications, ["AppliedAt", "RegisteredAt"], null),
            (WorkgroupService.WorkgroupMemberships, ["JoinedAt", "LeftAt"], null),
            (WorkgroupService.WorkgroupLogEntries, ["CreatedAt"], "OccurredOn"),
            (WorkgroupService.WorkgroupMeetings, ["StartUtc", "EndUtc", "CreatedAt"], null),
            (WorkgroupService.WorkgroupDocuments, ["CreatedAt", "UpdatedAt"], null),
            (WorkgroupService.WorkgroupComments, ["CreatedAt"], null)
        };
        using var assertions = new AssertionScope();
        foreach (var (sliceName, instants, date) in temporalFields)
        {
            var slice = slices.Single(s => string.Equals(s.SectionName, sliceName, StringComparison.Ordinal));
            using var json = JsonDocument.Parse(JsonSerializer.Serialize(slice.Data, options));
            var row = json.RootElement.EnumerateArray().Should().ContainSingle().Subject;
            foreach (var field in instants)
            {
                row.GetProperty(field).ValueKind.Should().Be(JsonValueKind.String);
                row.GetProperty(field).ToString().Should().Be(
                    string.Equals(field, "EndUtc", StringComparison.Ordinal)
                        ? "2026-03-01T13:00:00Z" : "2026-03-01T12:00:00Z");
            }
            if (date is not null)
                row.GetProperty(date).ToString().Should().Be("2026-03-01");
        }
    }

    [HumansFact]
    public async Task Export_GroupsAppliedFor_AreIncluded()
    {
        // AppliedByUserId is attribution the register keeps on the group row itself. The
        // erasure nulls it, so Art. 15 has to disclose it — the pairing this test pins.
        // The harness seeds the coordinator as the applicant, which is the real shape: the
        // person who applies is the group's first coordinator.
        var applicant = SeedUser("Applicant");
        var workgroup = await SeedWorkgroupAsync(status: WorkgroupStatus.Applied, coordinatorUserId: applicant);

        var slices = await NewService().ContributeForUserAsync(applicant, CancellationToken.None);

        var applications = slices.Single(s =>
            string.Equals(s.SectionName, WorkgroupService.WorkgroupApplications, StringComparison.Ordinal));
        applications.Data.Should().NotBeNull();
        JsonSerializer.Serialize(applications.Data).Should().Contain(workgroup.Name);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(applications.Data));
        json.RootElement.EnumerateArray().Single().GetProperty("RegisteredAt").ValueKind
            .Should().Be(JsonValueKind.Null);

        await NewService().EraseForUserAsync(applicant, CancellationToken.None);

        var erased = await NewService().ContributeForUserAsync(applicant, CancellationToken.None);
        erased.Single(s =>
                string.Equals(s.SectionName, WorkgroupService.WorkgroupApplications, StringComparison.Ordinal))
            .Data.Should().BeEquivalentTo(Array.Empty<object>());
    }

    [HumansFact]
    public async Task Export_CommentsRespondedOrHidden_AreIncluded()
    {
        // The erasure nulls all three attribution columns, so the export has to show all three:
        // a responder or moderator's id is stored on somebody else's comment.
        var workgroup = await SeedWorkgroupAsync();
        var moderator = workgroup.Members.Single().UserId;
        var stranger = SeedUser("Stranger");
        var document = await AddDocumentAsync(workgroup.Id, WorkgroupDocumentStatus.Published, body: "Body");
        var theirs = await AddCommentAsync(document.Id, authorUserId: stranger);

        await using (var ctx = OpenContext())
        {
            var row = await ctx.Comments.SingleAsync(c => c.Id == theirs.Id);
            row.RespondedByUserId = moderator;
            row.HiddenByUserId = moderator;
            await ctx.SaveChangesAsync();
        }

        var slices = await NewService().ContributeForUserAsync(moderator, CancellationToken.None);

        var comments = slices.Single(s =>
            string.Equals(s.SectionName, WorkgroupService.WorkgroupComments, StringComparison.Ordinal)).Data;
        comments.Should().NotBeNull();
        ((System.Collections.IEnumerable)comments).Cast<object>().Should().ContainSingle();
    }

    [HumansFact]
    public async Task Erase_Attribution_IsNulledBodiesKept()
    {
        var workgroup = await SeedWorkgroupAsync();
        // Read the seeded coordinator before adding the second: AddMemberAsync appends to the
        // same tracked collection, so Single() afterwards would see two.
        var author = workgroup.Members.Single().UserId;
        var second = SeedUser("Second coordinator");
        await AddMemberAsync(workgroup.Id, second, WorkgroupMemberRole.Coordinator);
        var entry = await AddLogEntryAsync(workgroup.Id, WorkgroupLogKind.Update, authorUserId: author);
        var document = await AddDocumentAsync(workgroup.Id, WorkgroupDocumentStatus.Published, body: "Body");
        var comment = await AddCommentAsync(document.Id, authorUserId: author);
        // Mutate the entry/comment bodies through EF directly: the seeders don't set bodies.
        await using (var ctx = OpenContext())
        {
            var trackedEntry = await ctx.LogEntries.SingleAsync(e => e.Id == entry.Id);
            trackedEntry.Body = "What we decided and why";
            await ctx.SaveChangesAsync();
        }

        await NewService().EraseForUserAsync(author, CancellationToken.None);

        await using var reload = OpenContext();
        (await reload.Members.CountAsync(m => m.UserId == author)).Should().Be(0);
        var reloadedEntry = await reload.LogEntries.SingleAsync(e => e.Id == entry.Id);
        reloadedEntry.AuthorUserId.Should().BeNull();
        reloadedEntry.Body.Should().Be("What we decided and why");
        var reloadedComment = await reload.Comments.SingleAsync(c => c.Id == comment.Id);
        reloadedComment.AuthorUserId.Should().BeNull();
        reloadedComment.Body.Should().Be(comment.Body);
    }

    [HumansFact]
    public async Task Erase_LastCoordinator_NotifiesBoard()
    {
        var workgroup = await SeedWorkgroupAsync(status: WorkgroupStatus.Active);
        var onlyCoordinator = workgroup.Members.Single().UserId;

        await NewService().EraseForUserAsync(onlyCoordinator, CancellationToken.None);

        await RoleNotifications.Received(1).SendToRoleAsync(
            Arg.Any<NotificationSourceDefinition>(),
            Arg.Any<NotificationClass>(),
            Arg.Any<NotificationPriority>(),
            Arg.Any<string>(), RoleNames.Board, Arg.Any<string?>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Erase_LongGroupName_DispatchesFullBoardNotice()
    {
        var group = await SeedWorkgroupAsync(name: new string('x', 200));
        await NewService().EraseForUserAsync(group.Members.Single().UserId, CancellationToken.None);

        var notice = NotificationCalls().Should().ContainSingle().Subject.GetArguments();
        notice[3].Should().Be($"No coordinator: {group.Name}");
        notice[5].Should().Be("The group's only coordinator was erased under GDPR. Name a coordinator from its members.");
    }

    [HumansFact]
    public async Task Erase_SecondCoordinatorRemains_DoesNotNotifyBoard()
    {
        var workgroup = await SeedWorkgroupAsync(status: WorkgroupStatus.Active);
        var first = workgroup.Members.Single().UserId;
        var second = SeedUser("Second coordinator");
        await AddMemberAsync(workgroup.Id, second, WorkgroupMemberRole.Coordinator);

        await NewService().EraseForUserAsync(first, CancellationToken.None);

        await RoleNotifications.DidNotReceive().SendToRoleAsync(
            Arg.Any<NotificationSourceDefinition>(),
            Arg.Any<NotificationClass>(),
            Arg.Any<NotificationPriority>(),
            Arg.Any<string>(), RoleNames.Board, Arg.Any<string?>(),
            Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task Reassign_DuplicateMemberships_AreCollapsed()
    {
        var workgroup = await SeedWorkgroupAsync();
        var source = SeedUser("Old account");
        var target = SeedUser("New account");
        await AddMemberAsync(workgroup.Id, source);
        await AddMemberAsync(workgroup.Id, target);
        var entry = await AddLogEntryAsync(workgroup.Id, WorkgroupLogKind.Update, authorUserId: source);

        await NewService().ReassignAsync(source, target, SeedUser("Actor"), Clock.GetCurrentInstant(), CancellationToken.None);

        await using var ctx = OpenContext();
        (await ctx.Members.CountAsync(m => m.WorkgroupId == workgroup.Id && m.LeftAt == null)).Should().Be(2); // coordinator + target
        (await ctx.Members.CountAsync(m => m.UserId == target && m.LeftAt == null)).Should().Be(1);
        (await ctx.LogEntries.SingleAsync(e => e.Id == entry.Id)).AuthorUserId.Should().Be(target);
    }
}
