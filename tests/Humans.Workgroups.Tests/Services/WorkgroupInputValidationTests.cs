using AwesomeAssertions;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Humans.Workgroups.Domain;
using Humans.Workgroups.Models;
using Humans.Workgroups.Services;
using Humans.Workgroups.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NSubstitute;
using Xunit;

namespace Humans.Workgroups.Tests.Services;

public sealed class WorkgroupInputValidationTests : WorkgroupsTestHarness
{
    [HumansTheory]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,hello")]
    [InlineData("//discord.com/channels/123")]
    [InlineData("ftp://example.org/channel")]
    public Task Apply_UnsafeDiscordUrl_IsRejectedBeforeMutation(string url) => AssertDiscordRejectedAsync(url,
        async (service, actor, _, application) => await service.As(Caller, actor).ApplyAsync(application));

    [HumansFact]
    public Task RegisterExisting_UnsafeDiscordUrl_IsRejectedBeforeMutation() => AssertDiscordRejectedAsync(
        "javascript:alert(1)",
        async (service, actor, _, application) => await service.As(Caller, actor).RegisterExistingAsync(
            new WorkgroupBootstrap(application, actor, Clock.GetCurrentInstant())));

    [HumansFact]
    public Task EditRegister_UnsafeDiscordUrl_IsRejectedBeforeMutation() => AssertDiscordRejectedAsync(
        "javascript:alert(1)",
        async (service, actor, groupId, application) => await service.As(Caller, actor).EditRegisterAsync(groupId,
            new WorkgroupRegisterEdit(application.Name, application.Purpose, application.Deliverable,
                application.DeliverableKind, application.Audience, null, application.DiscordChannelUrl)));

    private async Task AssertDiscordRejectedAsync(
        string url,
        Func<WorkgroupService, Guid, Guid, WorkgroupApplication, Task<WorkgroupMutationResult>> write)
    {
        var group = await SeedWorkgroupAsync();
        var actor = group.Members.Single().UserId;
        var service = NewService();
        var application = new WorkgroupApplication("New group", "Purpose", "Report",
            WorkgroupDeliverableKind.Report, WorkgroupAudience.Board, null, url, null);
        var result = await write(service, actor, group.Id, application);

        result.Refusal.Should().NotBeNull();
        result.Refusal.Key.Should().Be("Workgroups_Error_DiscordUrlInvalid");
        await using var db = OpenContext();
        var saved = (await db.Workgroups.ToListAsync()).Should().ContainSingle().Subject;
        saved.Name.Should().Be(group.Name);
        saved.DiscordChannelUrl.Should().Be(group.DiscordChannelUrl);
        AuditLog.ReceivedCalls().Should().BeEmpty();
    }

    [HumansTheory]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("data:text/html,hello", null)]
    [InlineData("https://discord.com/channels/123", "https://discord.com/channels/123")]
    [InlineData(" http://example.org/channel ", "http://example.org/channel")]
    public async Task DiscordLink_ProjectionOmitsUnsafeLegacyValuesWithoutChangingStorage(string url, string? expected)
    {
        var group = await SeedWorkgroupAsync();
        await using (var db = OpenContext())
        {
            var saved = await db.Workgroups.SingleAsync();
            saved.DiscordChannelUrl = url;
            await db.SaveChangesAsync();
        }

        var info = await NewService().GetByIdAsync(group.Id);

        info!.DiscordChannelUrl.Should().Be(expected);
        await using var check = OpenContext();
        (await check.Workgroups.SingleAsync()).DiscordChannelUrl.Should().Be(url);
    }

    [HumansFact]
    public void MeetingForm_AcceptsAConferencingUrlAtTheStorageLimit()
    {
        var model = new MeetingFormViewModel
        {
            Slug = "planning",
            Title = "Meeting",
            LocationUrl = "https://example.org/".PadRight(2000, 'x'),
        };
        var errors = new List<ValidationResult>();

        Validator.TryValidateObject(model, new ValidationContext(model), errors, validateAllProperties: true)
            .Should().BeTrue();
    }

    // <input type="number"> posts "12.34" in every culture; a comma-decimal request culture must
    // not read it as 1234.
    [HumansTheory]
    [InlineData("es-ES", "12.34")]
    [InlineData("de-DE", "12.34")]
    [InlineData("es-ES", "1.234e1")]
    [InlineData("de-DE", "1234e-2")]
    public void BudgetForm_ParsesAmountInvariantlyWhateverTheRequestCulture(string culture, string amount)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var model = new WorkgroupBudgetFormViewModel { HasBudget = true, Amount = amount };

            model.ToSave().Amount.Should().Be(12.34m);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [HumansTheory]
    [InlineData(true, null, "create", false)]
    [InlineData(true, "100", null, false)]
    [InlineData(true, "100", "link", false)]
    [InlineData(true, "100", "62900170", true)]
    [InlineData(true, "100", "create", true)]
    [InlineData(true, "abc", "create", false)]
    [InlineData(true, "12,34", "create", false)]
    [InlineData(true, "1,234.56", "62900170", false)]
    [InlineData(true, "-1", "create", false)]
    [InlineData(false, null, null, true)]
    public void BudgetForm_Budgeted_RequiresAmountWithAccount(
        bool hasBudget, string? amount, string? account, bool valid)
    {
        var model = new WorkgroupBudgetFormViewModel
        {
            HasBudget = hasBudget,
            Amount = amount,
            Account = account,
        };
        var errors = new List<ValidationResult>();

        Validator.TryValidateObject(model, new ValidationContext(model), errors, validateAllProperties: true)
            .Should().Be(valid);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LogBody_RejectsOverflowWithoutChangingStoredEntries(bool editing)
    {
        var group = await SeedWorkgroupAsync();
        var service = NewService();
        var actor = group.Members.Single().UserId;
        var original = new string('x', 16000);
        var save = new WorkgroupLogEntrySave(WorkgroupLogKind.Update, Clock.GetCurrentInstant().InUtc().Date, null, original);
        var entryId = (await service.As(Caller, actor).AddLogEntryAsync(group.Id, save)).Value;

        Func<Task<WorkgroupMutationResult>> act = async () =>
        {
            if (editing)
                return await service.As(Caller, actor).UpdateLogEntryAsync(entryId, save with { Body = original + "x" });
            else
                return await service.As(Caller, actor).AddLogEntryAsync(group.Id, save with { Body = original + "x" });
        };

        var refusal = (await act()).Refusal;
        refusal.Should().NotBeNull();
        refusal.Key.Should().Be(WorkgroupErrorKeys.TextTooLong);
        refusal.Args.Should().Equal(16000);
        await using var ctx = OpenContext();
        var entries = await ctx.LogEntries.Where(e => e.WorkgroupId == group.Id).ToListAsync();
        entries.Should().ContainSingle().Which.Body.Should().Be(original);
    }

    [HumansFact]
    public Task Refuse_ReasonOverflow_IsRejectedBeforeChange() => AssertReasonOverflowAsync(WorkgroupStatus.Applied,
        (service, actor, group, reason) => service.As(Caller, actor).RefuseAsync(group, reason));

    [HumansFact]
    public Task Withdraw_ReasonOverflow_IsRejectedBeforeChange() => AssertReasonOverflowAsync(WorkgroupStatus.Active,
        (service, actor, group, reason) => service.As(Caller, actor).WithdrawAsync(group, reason));

    [HumansFact]
    public Task Close_ReasonOverflow_IsRejectedBeforeChange() => AssertReasonOverflowAsync(WorkgroupStatus.Active,
        (service, actor, group, reason) => service.As(Caller, actor).CloseAsync(group, reason));

    private async Task AssertReasonOverflowAsync(
        WorkgroupStatus initialStatus, Func<WorkgroupService, Guid, Guid, string, Task<WorkgroupMutationResult>> end)
    {
        var group = await SeedWorkgroupAsync(status: initialStatus);
        var service = NewService();
        var actor = SeedUser();
        var reason = new string('x', 4001);

        var refusal = (await end(service, actor, group.Id, reason)).Refusal;
        refusal.Should().NotBeNull();
        refusal.Key.Should().Be(WorkgroupErrorKeys.TextTooLong);
        refusal.Args.Should().Equal(4000);
        await using var ctx = OpenContext();
        var stored = await ctx.Workgroups.SingleAsync(w => w.Id == group.Id);
        stored.Status.Should().Be(initialStatus);
        stored.Reasons.Should().BeNull();
        (await ctx.LogEntries.AnyAsync(e => e.WorkgroupId == group.Id)).Should().BeFalse();
    }

    [HumansFact]
    public async Task LifecycleReasons_AcceptsTheStorageLimitAfterTrimming()
    {
        var group = await SeedWorkgroupAsync(status: WorkgroupStatus.Applied);
        var reason = new string('x', 4000);

        await NewService().As(Caller, SeedUser()).RefuseAsync(group.Id, "  " + reason + "  ");

        await using var ctx = OpenContext();
        (await ctx.Workgroups.SingleAsync(w => w.Id == group.Id)).Reasons.Should().Be(reason);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Disposition_NoteAtStorageLimit_IsEnforcedAfterTrimming(bool overflow) => AssertTextLimitAsync(
        overflow, WorkgroupDocumentStatus.Delivered, 4000,
        (service, actor, document, _, text) => service.As(Caller, actor)
            .RecordDispositionAsync(document.Id, WorkgroupDisposition.Accepted, text),
        (stored, content) =>
        {
            stored.Document.DispositionNote.Should().Be(overflow ? null : content);
            stored.Document.Disposition.Should().Be(overflow ? null : WorkgroupDisposition.Accepted);
        });

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Comment_TextAtStorageLimit_IsEnforcedAfterTrimming(bool overflow) => AssertTextLimitAsync(
        overflow, WorkgroupDocumentStatus.Published, 4000,
        async (service, actor, document, _, text) => await service.As(Caller, actor).AddCommentAsync(document.Id, "Scope", text),
        (stored, _) => stored.CommentCount.Should().Be(overflow ? 2 : 3));

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Response_TextAtStorageLimit_IsEnforcedAfterTrimming(bool overflow) => AssertTextLimitAsync(
        overflow, WorkgroupDocumentStatus.Published, 4000,
        (service, actor, _, comment, text) => service.As(Caller, actor)
            .RespondToCommentAsync(comment.Id, WorkgroupCommentDisposition.Accepted, text),
        (stored, content) =>
        {
            stored.Comment.Response.Should().Be(overflow ? null : content);
            stored.Comment.Disposition.Should().Be(overflow ? WorkgroupCommentDisposition.Pending : WorkgroupCommentDisposition.Accepted);
            stored.Second.Response.Should().BeNull();
        });

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CategoryResponse_TextAtStorageLimit_IsEnforcedAfterTrimming(bool overflow) => AssertTextLimitAsync(
        overflow, WorkgroupDocumentStatus.Published, 4000,
        (service, actor, document, _, text) => service.As(Caller, actor)
            .RespondToCategoryAsync(document.Id, "Scope", WorkgroupCommentDisposition.Accepted, text),
        (stored, content) =>
        {
            stored.Comment.Response.Should().Be(overflow ? null : content);
            stored.Comment.Disposition.Should().Be(overflow ? WorkgroupCommentDisposition.Pending : WorkgroupCommentDisposition.Accepted);
            stored.Second.Response.Should().Be(overflow ? null : content);
        });

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Hide_ReasonAtStorageLimit_IsEnforcedAfterTrimming(bool overflow) => AssertTextLimitAsync(
        overflow, WorkgroupDocumentStatus.Published, 500,
        (service, actor, _, comment, text) => service.As(Caller, actor).HideCommentAsync(comment.Id, text),
        (stored, content) =>
        {
            stored.Comment.HiddenReason.Should().Be(overflow ? null : content);
            stored.Comment.HiddenAt.HasValue.Should().Be(!overflow);
        });

    private sealed record StoredText(
        WorkgroupDocument Document, WorkgroupDocumentComment Comment, WorkgroupDocumentComment Second, int CommentCount);

    private async Task AssertTextLimitAsync(
        bool overflow, WorkgroupDocumentStatus status, int limit,
        Func<WorkgroupService, Guid, WorkgroupDocument, WorkgroupDocumentComment, string, Task<WorkgroupMutationResult>> write,
        Action<StoredText, string> verify)
    {
        var group = await SeedWorkgroupAsync();
        var actor = group.Members.Single().UserId;
        var now = Clock.GetCurrentInstant();
        var document = await AddDocumentAsync(group.Id, status,
            categories: ["Scope"], opensAt: now - Duration.FromHours(1), closesAt: now + Duration.FromHours(1));
        var comment = await AddCommentAsync(document.Id, authorUserId: actor);
        var second = await AddCommentAsync(document.Id, authorUserId: actor);
        var content = new string('x', limit + (overflow ? 1 : 0));
        var text = "  " + content + "  ";
        var service = NewService();

        var result = await write(service, actor, document, comment, text);

        if (overflow)
        {
            result.Refusal.Should().NotBeNull();
            result.Refusal.Key.Should().Be(WorkgroupErrorKeys.TextTooLong);
            result.Refusal.Args.Should().Equal(limit);
        }
        else
            result.Refusal.Should().BeNull();

        await using var ctx = OpenContext();
        verify(new StoredText(
            await ctx.Documents.SingleAsync(d => d.Id == document.Id),
            await ctx.Comments.SingleAsync(c => c.Id == comment.Id),
            await ctx.Comments.SingleAsync(c => c.Id == second.Id),
            await ctx.Comments.CountAsync(c => c.DocumentId == document.Id)), content);
        if (overflow)
        {
            (await ctx.LogEntries.AnyAsync(e => e.WorkgroupId == group.Id)).Should().BeFalse();
            AuditLog.ReceivedCalls().Should().BeEmpty();
            NotificationCalls().Should().BeEmpty();
            Email.ReceivedCalls().Should().BeEmpty();
        }
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MeetingUrl_OverStorageLimit_IsRejected(bool editing)
    {
        var group = await SeedWorkgroupAsync();
        var service = NewService();
        var now = Clock.GetCurrentInstant();
        var actor = group.Members.Single().UserId;
        var url = "https://example.org/".PadRight(2000, 'x');
        var save = new WorkgroupMeetingSave("Meeting", now, now.Plus(Duration.FromHours(1)), null, url, false);
        var meetingId = (await service.As(Caller, actor).CreateMeetingAsync(group.Id, save)).Value;
        Func<Task<WorkgroupMutationResult>> act = async () =>
        {
            if (editing)
                return await service.As(Caller, actor).UpdateMeetingAsync(meetingId, save with { LocationUrl = url + "x" });
            else
                return await service.As(Caller, actor).CreateMeetingAsync(group.Id, save with { LocationUrl = url + "x" });
        };

        var refusal = (await act()).Refusal;
        refusal.Should().NotBeNull();
        refusal.Key.Should().Be(WorkgroupErrorKeys.TextTooLong);
        refusal.Args.Should().Equal(2000);
        await using var ctx = OpenContext();
        var meetings = await ctx.Meetings.Where(m => m.WorkgroupId == group.Id).ToListAsync();
        meetings.Should().ContainSingle().Which.LocationUrl.Should().Be(url);
    }

    [HumansTheory]
    [InlineData("javascript:alert(1)")]
    [InlineData("meet.example.org/abc")]
    public async Task MeetingUrl_RejectsAnythingButAbsoluteHttp(string url)
    {
        var group = await SeedWorkgroupAsync();
        var now = Clock.GetCurrentInstant();
        var save = new WorkgroupMeetingSave("Meeting", now, now.Plus(Duration.FromHours(1)), null, url, false);

        var result = await NewService().As(Caller, group.Members.Single().UserId).CreateMeetingAsync(group.Id, save);

        result.Refusal!.Key.Should().Be(WorkgroupErrorKeys.LocationUrlInvalid);
    }
}
