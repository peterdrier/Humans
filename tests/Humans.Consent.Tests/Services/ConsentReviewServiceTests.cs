using AwesomeAssertions;
using Humans.Audit.Contracts;
using Humans.Base.Enums;
using Humans.Base.Interfaces;
using Humans.Consent.Contracts;
using Humans.Consent.Data;
using Humans.Consent.Domain;
using Humans.Consent.Services;
using Humans.Consent.ViewComponents;
using Humans.Onboarding.Contracts;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewComponents;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;
using Xunit;

namespace Humans.Consent.Tests.Services;

public sealed class ConsentReviewServiceTests : IDisposable
{
    private static readonly Instant Now = Instant.FromUtc(2026, 10, 21, 12, 0);
    private static readonly Instant Earlier = Instant.FromUtc(2026, 5, 1, 9, 0);

    private readonly FakeClock _clock = new(Now);
    private readonly IUserService _users = Substitute.For<IUserService>();
    private readonly IAuditLogService _audit = Substitute.For<IAuditLogService>();
    private readonly LegalDbContext _db;
    private readonly ConsentReviewService _sut;

    public ConsentReviewServiceTests()
    {
        var factory = new TestDbContextFactory<LegalDbContext>(
            TestDbOptions.InMemory<LegalDbContext>());
        _db = factory.CreateDbContext();
        _sut = new ConsentReviewService(new ConsentReviewRepository(factory), _users, _audit, _clock);
    }

    public void Dispose() => _db.Dispose();

    private UserInfo SeedUser(
        ProfileInfo? profile = null, UserState state = UserState.Active, Instant? mergedAt = null,
        string burnerName = "Ana", string firstName = "Ana", string lastName = "García")
    {
        var userId = Guid.NewGuid();
        var info = UserInfo.Create(
            new User { Id = userId, BurnerName = burnerName, FirstName = firstName, LastName = lastName, CreatedAt = Now, State = state, MergedAt = mergedAt },
            [], [],
            profile ?? UserFixtures.Profile());
        _users.GetUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(info);
        _users.GetRawUserInfoAsync(userId, Arg.Any<CancellationToken>()).Returns(info);
        return info;
    }

    private async Task SeedRowAsync(ConsentReview row)
    {
        _db.ConsentReviews.Add(row);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
    }

    private Task<ConsentReview?> RowAsync(Guid userId) =>
        _db.ConsentReviews.AsNoTracking().SingleOrDefaultAsync(r => r.UserId == userId);

    [HumansFact]
    public async Task Read_UsesTheStoredReview()
    {
        var user = SeedUser();
        await SeedRowAsync(new ConsentReview
        {
            UserId = user.Id,
            Status = ConsentCheckStatus.Cleared,
            IsApproved = true,
            Notes = "ok",
            UpdatedAt = Now,
        });

        var review = await _sut.GetReviewAsync(user.Id);
        review.Status.Should().Be(ConsentCheckStatus.Cleared);
        review.IsApproved.Should().BeTrue();
        review.Notes.Should().Be("ok");
        (await _sut.GetReviewsAsync())[user.Id].Should().Be(review);

        await _sut.RecordConsentCheckAsync(user.Id, ConsentCheckStatus.Flagged, Guid.NewGuid(), null);

        var row = await _sut.GetReviewAsync(user.Id);
        row.Status.Should().Be(ConsentCheckStatus.Flagged);
        row.IsApproved.Should().BeFalse();
        (await _sut.GetReviewsAsync())[user.Id].Should().Be(row);
    }

    [HumansFact]
    public async Task Read_NoReview_IsNone()
    {
        var user = SeedUser();

        (await _sut.GetReviewAsync(user.Id)).Should().Be(ConsentReviewInfo.None());
        (await _sut.GetReviewsAsync()).Should().NotContainKey(user.Id);
    }

    [HumansFact]
    public async Task Read_AMergedAwayId_ResolvesToTheSurvivorsReview()
    {
        var survivor = SeedUser();
        var archivedId = Guid.NewGuid();
        _users.GetUserInfoAsync(archivedId, Arg.Any<CancellationToken>()).Returns(survivor);
        await SeedRowAsync(new ConsentReview { UserId = survivor.Id, IsApproved = true, UpdatedAt = Now });

        (await _sut.GetReviewAsync(archivedId)).IsApproved.Should().BeTrue();
    }

    [HumansFact]
    public async Task Reject_AlreadyRejected_IsRefused()
    {
        var user = SeedUser(state: UserState.Rejected);
        await SeedRowAsync(new ConsentReview
        {
            UserId = user.Id,
            Status = ConsentCheckStatus.Flagged,
            RejectedAt = Earlier,
            RejectionReason = "dup",
            UpdatedAt = Now,
        });

        user.IsRejected.Should().BeTrue();
        var review = await _sut.GetReviewAsync(user.Id);
        review.IsRejected.Should().BeTrue();
        review.RejectionReason.Should().Be("dup");
        (await _sut.GetReviewsAsync())[user.Id].IsRejected.Should().BeTrue();
        review.IsConsentCheckFlagged(user).Should().BeFalse();
        (await _sut.RecordConsentCheckAsync(user.Id, ConsentCheckStatus.Cleared, Guid.NewGuid(), null))
            .ErrorKey.Should().Be("AlreadyRejected");
        (await _sut.RecordRejectionAsync(user.Id, Guid.NewGuid(), "again"))
            .ErrorKey.Should().Be("AlreadyRejected");
    }

    [HumansFact]
    public async Task RecordConsentCheck_Cleared_Approves()
    {
        var user = SeedUser();
        var reviewer = Guid.NewGuid();

        (await _sut.RecordConsentCheckAsync(user.Id, ConsentCheckStatus.Cleared, reviewer, "Looks good"))
            .Success.Should().BeTrue();

        (await RowAsync(user.Id)).Should().BeEquivalentTo(new
        {
            Status = ConsentCheckStatus.Cleared,
            IsApproved = true,
            CheckedAt = Now,
            CheckedByUserId = reviewer,
            Notes = "Looks good",
        }, o => o.ExcludingMissingMembers());
        await _audit.Received(1).LogAsync(
            ConsentAuditActions.ConsentCheckCleared, "Profile", user.Id, "Consent check cleared", reviewer);
    }

    [HumansTheory]
    [InlineData(ConsentCheckStatus.Cleared, 4000)]
    [InlineData(ConsentCheckStatus.Cleared, 4001)]
    [InlineData(ConsentCheckStatus.Flagged, 4000)]
    [InlineData(ConsentCheckStatus.Flagged, 4001)]
    public async Task RecordConsentCheck_NotesAtLimit_KeepUnicodeIntact(ConsentCheckStatus status, int characters)
    {
        var user = SeedUser();
        var text = string.Concat(Enumerable.Repeat("😀", characters));

        var result = await _sut.RecordConsentCheckAsync(user.Id, status, Guid.NewGuid(), text);

        await AssertTextLimitAsync(user.Id, result, characters, text, row => row.Notes);
    }

    [HumansTheory]
    [InlineData(4000)]
    [InlineData(4001)]
    public async Task RecordRejection_ReasonAtLimit_KeepsUnicodeIntact(int characters)
    {
        var user = SeedUser();
        var text = string.Concat(Enumerable.Repeat("😀", characters));

        var result = await _sut.RecordRejectionAsync(user.Id, Guid.NewGuid(), text);

        await AssertTextLimitAsync(user.Id, result, characters, text, row => row.RejectionReason);
    }

    private async Task AssertTextLimitAsync(
        Guid userId, OnboardingResult result, int characters, string text, Func<ConsentReview, string?> stored)
    {
        result.Success.Should().Be(characters <= 4000);
        if (characters > 4000)
        {
            result.ErrorKey.Should().Be("ReviewTextTooLong");
            (await _db.ConsentReviews.AnyAsync(r => r.UserId == userId)).Should().BeFalse();
            _audit.ReceivedCalls().Should().BeEmpty();
            return;
        }

        var row = await RowAsync(userId);
        row.Should().NotBeNull();
        stored(row).Should().Be(text);
    }

    [HumansTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OversizedText_DoesNotHideExistingRejection(bool clear)
    {
        var user = SeedUser();
        var reviewer = Guid.NewGuid();
        await _sut.RecordRejectionAsync(user.Id, reviewer, "Original reason");
        var text = new string('a', 4001);

        var result = clear
            ? await _sut.RecordConsentCheckAsync(user.Id, ConsentCheckStatus.Cleared, reviewer, text)
            : await _sut.RecordRejectionAsync(user.Id, reviewer, text);

        result.ErrorKey.Should().Be("AlreadyRejected");
        (await RowAsync(user.Id))!.RejectionReason.Should().Be("Original reason");
        _audit.ReceivedCalls().Should().BeEmpty();
    }

    [HumansFact]
    public async Task RecordConsentCheck_Flagged_ClearsApproval()
    {
        var user = SeedUser();
        await SeedRowAsync(new ConsentReview
        {
            UserId = user.Id,
            Status = ConsentCheckStatus.Cleared,
            IsApproved = true,
            UpdatedAt = Now,
        });

        var reviewer = Guid.NewGuid();
        (await _sut.RecordConsentCheckAsync(user.Id, ConsentCheckStatus.Flagged, reviewer, "Concern"))
            .Success.Should().BeTrue();

        var row = await RowAsync(user.Id);
        row!.Status.Should().Be(ConsentCheckStatus.Flagged);
        row.IsApproved.Should().BeFalse();
        await _audit.Received(1).LogAsync(
            ConsentAuditActions.ConsentCheckFlagged, "Profile", user.Id, "Consent check flagged: Concern", reviewer);
    }

    [HumansFact]
    public async Task RecordConsentCheck_RefusedWrite_AuditsNothing()
    {
        var user = SeedUser();
        (await _sut.RecordConsentCheckAsync(user.Id, ConsentCheckStatus.Flagged, Guid.NewGuid(), null)).Success.Should().BeTrue();
        _audit.ClearReceivedCalls();

        // A flagged-then-rejected member cannot be cleared; the refusal leaves no audit row.
        (await _sut.RecordRejectionAsync(user.Id, Guid.NewGuid(), "dup")).Success.Should().BeTrue();
        _audit.ClearReceivedCalls();
        (await _sut.RecordConsentCheckAsync(user.Id, ConsentCheckStatus.Cleared, Guid.NewGuid(), null))
            .Success.Should().BeFalse();

        await _audit.DidNotReceiveWithAnyArgs().LogAsync(null!, default!, default, default!, default(Guid));
    }

    [HumansFact]
    public async Task RecordConsentCheck_Pending_Throws()
    {
        var user = SeedUser();

        var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            _sut.RecordConsentCheckAsync(user.Id, ConsentCheckStatus.Pending, Guid.NewGuid(), null));

        ex.ParamName.Should().Be("status");
    }

    [HumansFact]
    public async Task RecordRejection_Stamps_ThenRefusesASecond()
    {
        var user = SeedUser();
        await SeedRowAsync(new ConsentReview
        {
            UserId = user.Id,
            Status = ConsentCheckStatus.Cleared,
            IsApproved = true,
            UpdatedAt = Now,
        });
        var reviewer = Guid.NewGuid();

        (await _sut.RecordRejectionAsync(user.Id, reviewer, "Spam account")).Success.Should().BeTrue();

        (await RowAsync(user.Id)).Should().BeEquivalentTo(new
        {
            Status = ConsentCheckStatus.Cleared,
            IsApproved = false,
            RejectionReason = "Spam account",
            RejectedAt = Now,
            RejectedByUserId = reviewer,
        }, o => o.ExcludingMissingMembers());
        (await _sut.RecordRejectionAsync(user.Id, reviewer, null)).ErrorKey.Should().Be("AlreadyRejected");
        (await _sut.RecordConsentCheckAsync(user.Id, ConsentCheckStatus.Cleared, reviewer, null))
            .ErrorKey.Should().Be("AlreadyRejected");
    }

    [HumansFact]
    public async Task SetConsentCheckPending_FlipsToPending()
    {
        var user = SeedUser();

        (await _sut.SetConsentCheckPendingAsync(user.Id)).Success.Should().BeTrue();

        (await RowAsync(user.Id))!.Status.Should().Be(ConsentCheckStatus.Pending);
    }

    [HumansFact]
    public async Task Writes_WithoutAProfile_ReturnNotFound()
    {
        var id = Guid.NewGuid();

        (await _sut.SetConsentCheckPendingAsync(id)).ErrorKey.Should().Be("NotFound");
        (await _sut.RecordRejectionAsync(id, Guid.NewGuid(), null)).ErrorKey.Should().Be("NotFound");
        (await RowAsync(id)).Should().BeNull();
    }

    [HumansFact]
    public async Task Export_CarriesTheRows_OrNothing()
    {
        var user = SeedUser();
        var none = SeedUser();
        await _sut.RecordRejectionAsync(user.Id, Guid.NewGuid(), "dup");

        var slice = (await _sut.ContributeForUserAsync(user.Id, CancellationToken.None)).Should().ContainSingle().Subject;
        slice.SectionName.Should().Be(ConsentReviewService.ConsentReviewSlice);
        slice.Data.Should().BeEquivalentTo(new[] { new { UserId = user.Id, RejectionReason = "dup" } },
            o => o.ExcludingMissingMembers());
        (await _sut.ContributeForUserAsync(none.Id, CancellationToken.None)).Single().Data.Should().BeNull();
    }

    [HumansFact]
    public async Task Erase_DropsTheFreeText_KeepsTheRecord()
    {
        var user = SeedUser();
        await _sut.RecordConsentCheckAsync(user.Id, ConsentCheckStatus.Flagged, Guid.NewGuid(), "note");
        await _sut.RecordRejectionAsync(user.Id, Guid.NewGuid(), "reason");

        await _sut.EraseForUserAsync(user.Id, CancellationToken.None);

        _sut.ErasureDeclaration[ConsentReviewService.ConsentReviewSlice].Should().StartWith("Retained");
        (await RowAsync(user.Id)).Should().BeEquivalentTo(new
        {
            Status = ConsentCheckStatus.Flagged,
            Notes = (string?)null,
            RejectionReason = (string?)null,
            RejectedAt = Now,
        }, o => o.ExcludingMissingMembers());
    }

    [HumansFact]
    public void Predicates_ReviewStateOrTombstone_GateResult()
    {
        var active = SeedUser();
        var tombstone = SeedUser(state: UserState.Merged, mergedAt: Earlier);
        var none = ConsentReviewInfo.None();
        var flagged = none with { Status = ConsentCheckStatus.Flagged };

        none.NeedsConsentReview(active).Should().BeTrue();
        (none with { IsApproved = true }).NeedsConsentReview(active).Should().BeFalse();
        none.NeedsConsentReview(tombstone).Should().BeFalse();
        none.NeedsConsentReview(active with { State = UserState.Rejected }).Should().BeFalse();
        // Fake accounts (gate terminal, dev personas) never count, so the queue, pill and meters agree.
        none.NeedsConsentReview(active with { IsFake = true }).Should().BeFalse();

        flagged.IsConsentCheckFlagged(active).Should().BeTrue();
        (flagged with { IsApproved = true }).IsConsentCheckFlagged(active).Should().BeTrue();
        (flagged with { RejectedAt = Earlier }).IsConsentCheckFlagged(active).Should().BeFalse();
        flagged.IsConsentCheckFlagged(active with { IsFake = true }).Should().BeFalse();
    }

    [HumansFact]
    public void UserParts_Contributed_HaveCardWithReason()
    {
        ((IUserPart)new Section()).Parts().Should().BeEquivalentTo(
        [
            new UserPart(UserPartSlots.AdminDetail, typeof(ConsentReviewCardViewComponent)),
            new UserPart(UserPartSlots.AccountStatus, typeof(RejectionReasonViewComponent)),
        ]);
    }

    [HumansFact]
    public async Task RejectionReason_OtherViewer_IsNotRendered()
    {
        var consent = Substitute.For<IConsentService>();
        var withReason = Guid.NewGuid();
        var withoutReason = Guid.NewGuid();
        consent.GetConsentReviewAsync(withReason, Arg.Any<CancellationToken>())
            .Returns(ConsentReviewInfo.None() with { RejectionReason = "dup", RejectedAt = Earlier });
        consent.GetConsentReviewAsync(withoutReason, Arg.Any<CancellationToken>())
            .Returns(ConsentReviewInfo.None() with { RejectedAt = Earlier });
        var component = WithContext(new RejectionReasonViewComponent(consent));

        (await component.InvokeAsync(withReason, ProfileCardViewMode.Self))
            .Should().BeOfType<ViewViewComponentResult>().Which.ViewData!.Model.Should().Be("dup");
        (await component.InvokeAsync(withReason, ProfileCardViewMode.Admin))
            .Should().BeOfType<ContentViewComponentResult>().Which.Content.Should().BeEmpty();
        (await component.InvokeAsync(withoutReason, ProfileCardViewMode.Self))
            .Should().BeOfType<ContentViewComponentResult>().Which.Content.Should().BeEmpty();
    }

    [HumansFact]
    public async Task ReviewCard_NonAdmin_IsNotRendered()
    {
        var reviewer = SeedUser(UserFixtures.Profile(), burnerName: "Rita", firstName: "R", lastName: "C");
        var user = SeedUser(state: UserState.Rejected);
        var consent = Substitute.For<IConsentService>();
        consent.GetConsentReviewAsync(user.Id, Arg.Any<CancellationToken>()).Returns(ConsentReviewInfo.None() with
        {
            Status = ConsentCheckStatus.Flagged,
            RejectionReason = "dup",
            RejectedAt = Earlier,
            RejectedByUserId = reviewer.Id,
        });
        var component = WithContext(new ConsentReviewCardViewComponent(consent, _users));

        (await component.InvokeAsync(user.Id, ProfileCardViewMode.Self))
            .Should().BeOfType<ContentViewComponentResult>().Which.Content.Should().BeEmpty();
        (await component.InvokeAsync(user.Id, ProfileCardViewMode.Admin))
            .Should().BeOfType<ViewViewComponentResult>().Which.ViewData!.Model.Should().BeEquivalentTo(new
            {
                IsRejected = true,
                Status = ConsentCheckStatus.Flagged,
                RejectionReason = "dup",
                RejectedAt = Earlier,
                RejectedByUserId = reviewer.Id,
            });
    }

    private static T WithContext<T>(T component) where T : ViewComponent
    {
        component.ViewComponentContext = new ViewComponentContext
        {
            ViewContext = new ViewContext
            {
                HttpContext = new DefaultHttpContext(),
                ViewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary()),
            },
        };
        return component;
    }
}
