using NSubstitute;
using Xunit;
using AwesomeAssertions;
using Humans.Workgroups.Domain;
using Humans.Workgroups.Services;
using Humans.Workgroups.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using NodaTime;
using Humans.Workgroups.Data;
using Humans.Users.Contracts;

namespace Humans.Workgroups.Tests.Services;

/// <summary>
/// Documents and their comment period (design §12, §20): publish, the comment window,
/// delivery freezing the body, disposition, and the bulk category response.
/// </summary>
public sealed class WorkgroupServiceDocumentTests : WorkgroupsTestHarness
{
    [HumansFact]
    public Task Publish_LogSaveFailure_LeavesDocumentUnchanged() => AssertLogSaveFailureAsync(
        WorkgroupDocumentStatus.Draft,
        (service, actor, document, _) => service.As(Caller, actor).PublishDocumentAsync(document.Id));

    [HumansFact]
    public Task OpenComments_LogSaveFailure_LeavesDocumentUnchanged() => AssertLogSaveFailureAsync(
        WorkgroupDocumentStatus.Published,
        (service, actor, document, now) => service.As(Caller, actor).OpenCommentsAsync(document.Id,
            new WorkgroupCommentWindow(now, now + Duration.FromDays(1), ["Timeline"])));

    [HumansFact]
    public Task CloseComments_LogSaveFailure_LeavesDocumentUnchanged() => AssertLogSaveFailureAsync(
        WorkgroupDocumentStatus.Published,
        (service, actor, document, _) => service.As(Caller, actor).CloseCommentsAsync(document.Id));

    [HumansFact]
    public Task Deliver_LogSaveFailure_LeavesDocumentUnchanged() => AssertLogSaveFailureAsync(
        WorkgroupDocumentStatus.Published,
        (service, actor, document, _) => service.As(Caller, actor).DeliverDocumentAsync(document.Id));

    [HumansFact]
    public Task Disposition_LogSaveFailure_LeavesDocumentUnchanged() => AssertLogSaveFailureAsync(
        WorkgroupDocumentStatus.Delivered,
        (service, actor, document, _) => service.As(Caller, actor)
            .RecordDispositionAsync(document.Id, WorkgroupDisposition.Accepted, "Agreed"));

    private async Task AssertLogSaveFailureAsync(
        WorkgroupDocumentStatus status,
        Func<WorkgroupService, Guid, WorkgroupDocument, Instant, Task> write)
    {
        var group = await SeedWorkgroupAsync();
        var actor = group.Members.Single().UserId;
        var now = Clock.GetCurrentInstant();
        var document = await AddDocumentAsync(group.Id, status, categories: ["Scope"],
            opensAt: now - Duration.FromDays(1), closesAt: now - Duration.FromHours(1));
        var options = new DbContextOptionsBuilder<WorkgroupsDbContext>(
                (DbContextOptions<WorkgroupsDbContext>)Db.GetService<IDbContextOptions>())
            .AddInterceptors(new FailDocumentLogSave()).Options;
        var service = NewService(new WorkgroupRepository(new TestDbContextFactory<WorkgroupsDbContext>(options)));
        Func<Task> mutate = () => write(service, actor, document, now);

        await mutate.Should().ThrowAsync<IOException>();

        await using var db = OpenContext();
        var saved = await db.Documents.AsNoTracking().SingleAsync();
        saved.Status.Should().Be(document.Status);
        saved.CommentCategories.Should().Equal(document.CommentCategories);
        saved.CommentsOpenAt.Should().Be(document.CommentsOpenAt);
        saved.CommentsCloseAt.Should().Be(document.CommentsCloseAt);
        saved.DeliveredAt.Should().Be(document.DeliveredAt);
        saved.Disposition.Should().Be(document.Disposition);
        saved.DispositionNote.Should().Be(document.DispositionNote);
        saved.DispositionAt.Should().Be(document.DispositionAt);
        saved.DispositionByUserId.Should().Be(document.DispositionByUserId);
        (await db.LogEntries.CountAsync()).Should().Be(0);
        AuditLog.ReceivedCalls().Should().BeEmpty();
        NotificationCalls().Should().BeEmpty();
    }

    private sealed class FailDocumentLogSave : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<WorkgroupLogEntry>().Any(e => e.State == EntityState.Added))
                throw new IOException("Document log persistence failed.");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [HumansFact]
    public Task Publish_CommittedWriteFinishesAfterCancellation() => AssertCommittedWriteAsync(
        WorkgroupDocumentStatus.Draft, reply: false, delivers: false,
        (service, actor, document, _, _, ct) => service.As(Caller, actor).PublishDocumentAsync(document.Id, ct));

    [HumansFact]
    public Task OpenComments_CommittedWriteFinishesAfterCancellation() => AssertCommittedWriteAsync(
        WorkgroupDocumentStatus.Published, reply: false, delivers: false,
        (service, actor, document, _, now, ct) => service.As(Caller, actor).OpenCommentsAsync(document.Id,
            new WorkgroupCommentWindow(now, now + Duration.FromDays(1), ["Scope"]), ct));

    [HumansFact]
    public Task CloseComments_CommittedWriteFinishesAfterCancellation() => AssertCommittedWriteAsync(
        WorkgroupDocumentStatus.Published, reply: false, delivers: false,
        (service, actor, document, _, _, ct) => service.As(Caller, actor).CloseCommentsAsync(document.Id, ct));

    [HumansFact]
    public Task Deliver_CommittedWriteFinishesAfterCancellation() => AssertCommittedWriteAsync(
        WorkgroupDocumentStatus.Published, reply: false, delivers: true,
        (service, actor, document, _, _, ct) => service.As(Caller, actor).DeliverDocumentAsync(document.Id, ct));

    [HumansFact]
    public Task RespondToComment_CommittedWriteFinishesAfterCancellation() => AssertCommittedWriteAsync(
        WorkgroupDocumentStatus.Published, reply: true, delivers: false,
        (service, actor, _, comment, _, ct) => service.As(Caller, actor)
            .RespondToCommentAsync(comment.Id, WorkgroupCommentDisposition.Accepted, "Agreed", ct));

    [HumansFact]
    public Task RespondToCategory_CommittedWriteFinishesAfterCancellation() => AssertCommittedWriteAsync(
        WorkgroupDocumentStatus.Published, reply: true, delivers: false,
        (service, actor, document, _, _, ct) => service.As(Caller, actor)
            .RespondToCategoryAsync(document.Id, "Scope", WorkgroupCommentDisposition.Accepted, "Agreed", ct));

    private async Task AssertCommittedWriteAsync(
        WorkgroupDocumentStatus status, bool reply, bool delivers,
        Func<WorkgroupService, Guid, WorkgroupDocument, WorkgroupDocumentComment, Instant, CancellationToken, Task> write)
    {
        var group = await SeedWorkgroupAsync();
        var actor = group.Members.Single().UserId;
        var now = Clock.GetCurrentInstant();
        var document = await AddDocumentAsync(group.Id, status,
            categories: ["Scope"], opensAt: now - Duration.FromDays(1), closesAt: now - Duration.FromHours(1));
        var comment = await AddCommentAsync(document.Id, authorUserId: actor);
        var people = await Users.GetUserInfosAsync([actor]);
        Users.GetUserInfosAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(c =>
            {
                c.Arg<CancellationToken>().ThrowIfCancellationRequested();
                return new ValueTask<IReadOnlyDictionary<Guid, UserInfo>>(people);
            });
        Roles.GetActiveUserIdsInRoleAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([actor]);
        using var cancellation = new CancellationTokenSource();
        var real = new WorkgroupRepository(DbFactory);
        var repository = Substitute.For<IWorkgroupRepository>();
        repository.GetWorkgroupAsync(group.Id, Arg.Any<CancellationToken>())
            .Returns(c => real.GetWorkgroupAsync(group.Id, c.Arg<CancellationToken>()));
        repository.GetDocumentAsync(document.Id, Arg.Any<CancellationToken>())
            .Returns(c => real.GetDocumentAsync(document.Id, c.Arg<CancellationToken>()));
        repository.GetCommentAsync(comment.Id, Arg.Any<CancellationToken>())
            .Returns(c => real.GetCommentAsync(comment.Id, c.Arg<CancellationToken>()));
        repository.UpdateDocumentAsync(Arg.Any<WorkgroupDocument>(), Arg.Any<CancellationToken>(),
                Arg.Any<IReadOnlyList<WorkgroupLogEntry>?>())
            .Returns(async c =>
            {
                c.Arg<CancellationToken>().Should().Be(cancellation.Token);
                await real.UpdateDocumentAsync(c.Arg<WorkgroupDocument>(), c.Arg<CancellationToken>(),
                    c.Arg<IReadOnlyList<WorkgroupLogEntry>?>());
                await cancellation.CancelAsync();
            });
        repository.UpdateCommentsAsync(Arg.Any<IReadOnlyList<WorkgroupDocumentComment>>(), Arg.Any<CancellationToken>())
            .Returns(async c =>
            {
                c.Arg<CancellationToken>().Should().Be(cancellation.Token);
                await real.UpdateCommentsAsync(c.Arg<IReadOnlyList<WorkgroupDocumentComment>>(), c.Arg<CancellationToken>());
                await cancellation.CancelAsync();
            });
        repository.AddLogEntryAsync(Arg.Any<WorkgroupLogEntry>(), Arg.Any<CancellationToken>())
            .Returns(c => real.AddLogEntryAsync(c.Arg<WorkgroupLogEntry>(), c.Arg<CancellationToken>()));
        var service = NewService(repository);
        Func<Task> mutate = () => write(service, actor, document, comment, now, cancellation.Token);

        await mutate.Should().NotThrowAsync();

        await using var db = OpenContext();
        (await db.LogEntries.CountAsync(e => e.WorkgroupId == group.Id)).Should().Be(reply ? 0 : 1);
        if (reply) (await db.Comments.FindAsync([comment.Id]))!.Disposition.Should().Be(WorkgroupCommentDisposition.Accepted);
        await repository.DidNotReceive().AddLogEntryAsync(Arg.Any<WorkgroupLogEntry>(), cancellation.Token);
        NotificationCalls().Should().BeEmpty();
        if (delivers)
        {
            Email.ReceivedCalls().Should().ContainSingle().Which.GetArguments()
                .OfType<CancellationToken>().Should().ContainSingle().Which.Should().Be(CancellationToken.None);
        }
    }

    [HumansFact]
    public async Task Publish_Draft_KeepsActivityInRegister()
    {
        var group = await SeedWorkgroupAsync();
        var document = await AddDocumentAsync(group.Id);
        await NewService().As(Caller, group.Members.Single().UserId).PublishDocumentAsync(document.Id);

        var current = (await NewService().GetByIdAsync(group.Id))!;
        current.Documents.Single().Status.Should().Be(WorkgroupDocumentStatus.Published);
        NotificationCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task DeferredDisposition_StaysQueuedUntilAFinalReply()
    {
        var group = await SeedWorkgroupAsync();
        var document = await AddDocumentAsync(group.Id, WorkgroupDocumentStatus.Delivered,
            deliveredAt: Clock.GetCurrentInstant().Minus(Duration.FromDays(61)));
        var service = NewService();
        var actor = SeedUser();

        await service.As(Caller, actor).RecordDispositionAsync(document.Id, WorkgroupDisposition.Deferred, "Next meeting");
        var info = (await service.GetByIdAsync(group.Id))!;
        info.AwaitingDisposition().Should().ContainSingle(d => d.Id == document.Id);
        info.HasOverdueDisposition(Clock.GetCurrentInstant()).Should().BeTrue();

        await service.As(Caller, actor).RecordDispositionAsync(document.Id, WorkgroupDisposition.Accepted, "Agreed");
        (await service.GetByIdAsync(group.Id))!.AwaitingDisposition().Should().BeEmpty();
    }

    [HumansFact]
    public async Task Publish_ADraftWithABody_Succeeds()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var document = await AddDocumentAsync(workgroup.Id, body: "Something to publish");

        await NewService().As(Caller, member).PublishDocumentAsync(document.Id);

        await using var ctx = OpenContext();
        (await ctx.Documents.SingleAsync(d => d.Id == document.Id)).Status
            .Should().Be(WorkgroupDocumentStatus.Published);
    }

    [HumansFact]
    public async Task Publish_AnEmptyBody_ReturnsARefusal()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var document = await AddDocumentAsync(workgroup.Id, body: "");

        var act = () => NewService().As(Caller, member).PublishDocumentAsync(document.Id);

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.BodyRequired);
    }

    [HumansFact]
    public async Task Publish_AlreadyPublished_ReturnsARefusal()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var document = await AddDocumentAsync(workgroup.Id, WorkgroupDocumentStatus.Published, body: "Body");

        var act = () => NewService().As(Caller, member).PublishDocumentAsync(document.Id);

        (await act()).Refusal.Should().NotBeNull();
    }

    [HumansFact]
    public async Task OpenComments_OnADraft_ReturnsARefusal()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var document = await AddDocumentAsync(workgroup.Id);
        var now = Clock.GetCurrentInstant();

        var act = () => NewService().As(Caller, member).OpenCommentsAsync(
            document.Id, new WorkgroupCommentWindow(now, now.Plus(Duration.FromDays(1)), ["Scope"]));

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.NotPublished);
    }

    [HumansFact]
    public async Task OpenComments_WithNoCategories_ReturnsARefusal()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var document = await AddDocumentAsync(workgroup.Id, WorkgroupDocumentStatus.Published, body: "Body");
        var now = Clock.GetCurrentInstant();

        var act = () => NewService().As(Caller, member).OpenCommentsAsync(
            document.Id, new WorkgroupCommentWindow(now, now.Plus(Duration.FromDays(1)), []));

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.CategoriesRequired);
    }

    [HumansFact]
    public async Task OpenComments_TooLongCategory_IsRefused()
    {
        // The window would open, then every comment filed under that category would fail to
        // persist against the 100-character Category column.
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var document = await AddDocumentAsync(workgroup.Id, WorkgroupDocumentStatus.Published, body: "Body");
        var now = Clock.GetCurrentInstant();

        var act = () => NewService().As(Caller, member).OpenCommentsAsync(
            document.Id,
            new WorkgroupCommentWindow(now, now.Plus(Duration.FromDays(1)), [new string('c', 101)]));

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.CategoryTooLong);
    }

    [HumansFact]
    public async Task OpenComments_ClosingBeforeItOpens_ReturnsARefusal()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var document = await AddDocumentAsync(workgroup.Id, WorkgroupDocumentStatus.Published, body: "Body");
        var now = Clock.GetCurrentInstant();

        var act = () => NewService().As(Caller, member).OpenCommentsAsync(
            document.Id, new WorkgroupCommentWindow(now, now, ["Scope"]));

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.WindowInvalid);
    }

    [HumansFact]
    public async Task OpenComments_OnAPublishedDocumentWithCategories_Succeeds()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var document = await AddDocumentAsync(workgroup.Id, WorkgroupDocumentStatus.Published, body: "Body");
        var now = Clock.GetCurrentInstant();

        await NewService().As(Caller, member).OpenCommentsAsync(
            document.Id,
            new WorkgroupCommentWindow(now, now.Plus(Duration.FromDays(7)), ["Scope", "Wording"]));

        await using var ctx = OpenContext();
        var reloaded = await ctx.Documents.SingleAsync(d => d.Id == document.Id);
        reloaded.CommentCategories.Should().BeEquivalentTo(["Scope", "Wording"]);
        reloaded.CommentsOpenAt.Should().Be(now);
    }

    [HumansFact]
    public async Task Deliver_APublishedDocument_FreezesTheBody()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var document = await AddDocumentAsync(workgroup.Id, WorkgroupDocumentStatus.Published, body: "Body");

        await NewService().As(Caller, member).DeliverDocumentAsync(document.Id);

        var act = () => NewService().As(Caller, member).UpdateDocumentAsync(
            document.Id, new WorkgroupDocumentSave("New title", WorkgroupDocumentKind.Deliverable, "Edited"));

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.DocumentFrozen);
    }

    [HumansFact]
    public async Task Deliver_ADraft_ReturnsARefusal()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var document = await AddDocumentAsync(workgroup.Id);

        var act = () => NewService().As(Caller, member).DeliverDocumentAsync(document.Id);

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.NotPublished);
    }

    [HumansFact]
    public async Task Deliver_CommentWindowOpen_IsRefused()
    {
        // "A comment window ... must end before Delivered" (design §7): delivering mid-window
        // would freeze the body and cut a promised public comment period short.
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var now = Clock.GetCurrentInstant();
        var document = await AddDocumentAsync(
            workgroup.Id, WorkgroupDocumentStatus.Published, body: "Body",
            categories: ["Scope"], opensAt: now, closesAt: now + Duration.FromDays(7));

        var act = () => NewService().As(Caller, member).DeliverDocumentAsync(document.Id);

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.CommentsStillOpen);
    }

    [HumansFact]
    public async Task Deliver_AfterTheCommentWindowHasClosed_Succeeds()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var now = Clock.GetCurrentInstant();
        var document = await AddDocumentAsync(
            workgroup.Id, WorkgroupDocumentStatus.Published, body: "Body",
            categories: ["Scope"], opensAt: now - Duration.FromDays(7), closesAt: now - Duration.FromHours(1));

        await NewService().As(Caller, member).DeliverDocumentAsync(document.Id);

        await using var ctx = OpenContext();
        (await ctx.Documents.SingleAsync(d => d.Id == document.Id))
            .Status.Should().Be(WorkgroupDocumentStatus.Delivered);
    }

    [HumansFact]
    public async Task RecordDisposition_NotDelivered_IsRefused()
    {
        var workgroup = await SeedWorkgroupAsync();
        var document = await AddDocumentAsync(workgroup.Id, WorkgroupDocumentStatus.Published, body: "Body");

        var act = () => NewService().As(Caller, SeedUser()).RecordDispositionAsync(
            document.Id, WorkgroupDisposition.Accepted, "Great work");

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.NotDelivered);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecordDisposition_OnADeliveredDocument_Succeeds(bool dormant)
    {
        var workgroup = await SeedWorkgroupAsync(status: dormant ? WorkgroupStatus.Dormant : WorkgroupStatus.Active);
        var document = await AddDocumentAsync(
            workgroup.Id, WorkgroupDocumentStatus.Delivered, deliveredAt: Clock.GetCurrentInstant());

        await NewService().As(Caller, SeedUser()).RecordDispositionAsync(
            document.Id, WorkgroupDisposition.Accepted, "Great work");

        await using var ctx = OpenContext();
        var reloaded = await ctx.Documents.SingleAsync(d => d.Id == document.Id);
        reloaded.Disposition.Should().Be(WorkgroupDisposition.Accepted);
        reloaded.DispositionNote.Should().Be("Great work");
    }

    [HumansFact]
    public async Task RecordDisposition_WithoutANote_ReturnsARefusal()
    {
        var workgroup = await SeedWorkgroupAsync();
        var document = await AddDocumentAsync(
            workgroup.Id, WorkgroupDocumentStatus.Delivered, deliveredAt: Clock.GetCurrentInstant());

        var act = () => NewService().As(Caller, SeedUser()).RecordDispositionAsync(
            document.Id, WorkgroupDisposition.Accepted, " ");

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.ReasonsRequired);
    }

    [HumansFact]
    public async Task AddComment_UnknownCategory_ReturnsARefusal()
    {
        var workgroup = await SeedWorkgroupAsync();
        var now = Clock.GetCurrentInstant();
        var document = await AddDocumentAsync(
            workgroup.Id, WorkgroupDocumentStatus.Published, categories: ["Scope"],
            opensAt: now.Minus(Duration.FromHours(1)), closesAt: now.Plus(Duration.FromDays(1)));

        var act = () => NewService().As(Caller, SeedUser()).AddCommentAsync(document.Id, "Not-a-category", "Body");

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.UnknownCategory);
    }

    [HumansTheory]
    [InlineData(-2, -1)] // window already closed
    [InlineData(1, 2)]   // window not open yet
    public async Task AddComment_OutsideTheWindow_ReturnsARefusal(int openOffsetDays, int closeOffsetDays)
    {
        var workgroup = await SeedWorkgroupAsync();
        var now = Clock.GetCurrentInstant();
        var document = await AddDocumentAsync(
            workgroup.Id, WorkgroupDocumentStatus.Published, categories: ["Scope"],
            opensAt: now.Plus(Duration.FromDays(openOffsetDays)),
            closesAt: now.Plus(Duration.FromDays(closeOffsetDays)));

        var act = () => NewService().As(Caller, SeedUser()).AddCommentAsync(document.Id, "Scope", "Body");

        (await act()).Refusal!.Key
            .Should().Be(WorkgroupErrorKeys.CommentsClosed);
    }

    [HumansFact]
    public async Task AddComment_NonMemberSensitiveGroup_IsRefused()
    {
        var workgroup = await SeedWorkgroupAsync(isSensitive: true);
        var now = Clock.GetCurrentInstant();
        var document = await AddDocumentAsync(
            workgroup.Id, WorkgroupDocumentStatus.Published, categories: ["Scope"],
            opensAt: now - Duration.FromHours(1), closesAt: now + Duration.FromHours(1));

        var outsider = await NewService().As(Caller, SeedUser()).AddCommentAsync(document.Id, "Scope", "Body");
        var member = await NewService().As(Caller, workgroup.Members.Single().UserId).AddCommentAsync(document.Id, "Scope", "Body");

        outsider.Refusal!.Key.Should().Be(WorkgroupErrorKeys.MembersOnly);
        member.Refusal.Should().BeNull();
    }

    [HumansFact]
    public async Task AddComment_InsideTheWindow_Succeeds()
    {
        var workgroup = await SeedWorkgroupAsync();
        var now = Clock.GetCurrentInstant();
        var document = await AddDocumentAsync(
            workgroup.Id, WorkgroupDocumentStatus.Published, categories: ["Scope"],
            opensAt: now.Minus(Duration.FromHours(1)), closesAt: now.Plus(Duration.FromDays(1)));

        var id = (await NewService().As(Caller, SeedUser()).AddCommentAsync(document.Id, "Scope", "Looks good")).Value;

        await using var ctx = OpenContext();
        (await ctx.Comments.SingleAsync(c => c.Id == id)).Disposition
            .Should().Be(WorkgroupCommentDisposition.Pending);
    }

    [HumansFact]
    public async Task RespondToCategory_LeavesAlreadyAnsweredCommentsUntouched()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var document = await AddDocumentAsync(
            workgroup.Id, WorkgroupDocumentStatus.Published, categories: ["Scope", "Wording"]);
        var alreadyAnswered = await AddCommentAsync(
            document.Id, category: "Scope", disposition: WorkgroupCommentDisposition.Incorporated);
        var pendingScope = await AddCommentAsync(document.Id, category: "Scope");
        var pendingOtherCategory = await AddCommentAsync(document.Id, category: "Wording");

        await NewService().As(Caller, member).RespondToCategoryAsync(
            document.Id, "Scope", WorkgroupCommentDisposition.Accepted, "Thanks all");

        await using var ctx = OpenContext();
        (await ctx.Comments.SingleAsync(c => c.Id == alreadyAnswered.Id)).Disposition
            .Should().Be(WorkgroupCommentDisposition.Incorporated, "an already-answered comment keeps its own answer");
        (await ctx.Comments.SingleAsync(c => c.Id == pendingScope.Id)).Disposition
            .Should().Be(WorkgroupCommentDisposition.Accepted);
        (await ctx.Comments.SingleAsync(c => c.Id == pendingOtherCategory.Id)).Disposition
            .Should().Be(WorkgroupCommentDisposition.Pending, "a different category is untouched by the bulk pass");
    }

    [HumansFact]
    public async Task RespondToCategory_SkipsHiddenComments()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var document = await AddDocumentAsync(
            workgroup.Id, WorkgroupDocumentStatus.Published, categories: ["Scope"]);
        var hidden = await AddCommentAsync(document.Id, category: "Scope");
        await NewService().As(Caller, member).HideCommentAsync(hidden.Id, "Off-topic");

        await NewService().As(Caller, member).RespondToCategoryAsync(
            document.Id, "Scope", WorkgroupCommentDisposition.Accepted, "Thanks");

        await using var ctx = OpenContext();
        (await ctx.Comments.SingleAsync(c => c.Id == hidden.Id)).Disposition
            .Should().Be(WorkgroupCommentDisposition.Pending);
    }

    [HumansFact]
    public async Task HideComment_AuditsTheReason()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var document = await AddDocumentAsync(workgroup.Id, WorkgroupDocumentStatus.Published, categories: ["Scope"]);
        var comment = await AddCommentAsync(document.Id, category: "Scope");

        await NewService().As(Caller, member).HideCommentAsync(comment.Id, "Off-topic");

        await AuditLog.Received(1).LogAsync(
            WorkgroupsAuditActions.WorkgroupCommentHidden, WorkgroupsAuditSubjectTypes.WorkgroupComment, comment.Id,
            Arg.Is<string>(text => text.Contains("Off-topic", StringComparison.Ordinal)),
            member, Arg.Any<Guid?>(), Arg.Any<string?>());
    }

    [HumansFact]
    public async Task CloseComments_WindowOpen_EndsItNow()
    {
        var workgroup = await SeedWorkgroupAsync();
        var member = workgroup.Members.Single().UserId;
        var now = Clock.GetCurrentInstant();
        var document = await AddDocumentAsync(
            workgroup.Id, WorkgroupDocumentStatus.Published, categories: ["Scope"],
            opensAt: now.Minus(Duration.FromDays(1)), closesAt: now.Plus(Duration.FromDays(1)));
        var comment = await AddCommentAsync(document.Id, category: "Scope");

        await NewService().As(Caller, member).CloseCommentsAsync(document.Id);

        await using var ctx = OpenContext();
        (await ctx.Documents.SingleAsync(d => d.Id == document.Id)).CommentsCloseAt.Should().Be(now);
        (await ctx.Comments.AnyAsync(c => c.Id == comment.Id)).Should().BeTrue();
    }
}
