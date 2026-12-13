using System.Security.Claims;
using AwesomeAssertions;
using Humans.Events.Services;
using Humans.Events.Services.Dtos;
using Humans.Integration.Tests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;
using Humans.Events.Domain;

namespace Humans.Integration.Tests.Services;

/// <summary>
/// Writes and reads through the DI-resolved Singleton <see cref="CachingEventService"/>: a decorator that forgets to
/// invalidate after a write is a silent bug the architecture ratchets can't see.
/// </summary>
public class CachingEventServiceTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    [HumansFact]
    public async Task CreateCategoryAsync_Decorator_VisibleToNextRead()
    {
        var svc = Factory.Services.GetRequiredService<IEventManagement>();
        svc.Should().BeOfType<CachingEventService>(
            "the unkeyed IEventManagement registration must resolve to the Singleton decorator");

        // Warm first so the read hits the cache, not a lazy load.
        await ((CachingEventService)svc).WarmAllAsync();

        var slug = $"itest-cat-{Guid.NewGuid():N}";
        var category = new EventCategory
        {
            Id = Guid.NewGuid(),
            Name = "Integration test category",
            Slug = slug,
            IsSensitive = false,
            DisplayOrder = await svc.GetNextCategoryOrderAsync(),
            IsActive = true,
        };

        await svc.CreateCategoryAsync(category);

        // A write that didn't invalidate (or an invalidator wired to another instance) leaves the new row out.
        var active = await svc.GetActiveCategoriesAsync();
        active.Should().ContainSingle(c => c.Slug == slug)
            .Which.Name.Should().Be("Integration test category");
    }

    [HumansFact]
    public async Task UpdateCategoryAsync_Decorator_UpdatesCachedProjection()
    {
        var svc = Factory.Services.GetRequiredService<IEventManagement>();
        await ((CachingEventService)svc).WarmAllAsync();

        var slug = $"itest-rename-{Guid.NewGuid():N}";
        var category = new EventCategory
        {
            Id = Guid.NewGuid(),
            Name = "Original name",
            Slug = slug,
            IsSensitive = false,
            DisplayOrder = await svc.GetNextCategoryOrderAsync(),
            IsActive = true,
        };
        await svc.CreateCategoryAsync(category);

        category.Name = "Renamed via decorator";
        await svc.UpdateCategoryAsync(category);

        // The rename must refresh the category list and the approved-events projection's flattened CategoryName.
        var active = await svc.GetActiveCategoriesAsync();
        active.Should().ContainSingle(c => c.Slug == slug)
            .Which.Name.Should().Be("Renamed via decorator");
    }

    [HumansFact]
    public async Task GetCategoryAsync_Inactive_ReturnsCategory()
    {
        // GetCategoryAsync must see inactive rows, or EditCategory breaks for them: the IsActive filter belongs in
        // GetActive*Async, not the snapshot.
        var svc = Factory.Services.GetRequiredService<IEventManagement>();
        await ((CachingEventService)svc).WarmAllAsync();

        var slug = $"itest-inactive-cat-{Guid.NewGuid():N}";
        var category = new EventCategory
        {
            Id = Guid.NewGuid(),
            Name = "Inactive cat",
            Slug = slug,
            IsSensitive = false,
            DisplayOrder = await svc.GetNextCategoryOrderAsync(),
            IsActive = false,
        };
        await svc.CreateCategoryAsync(category);

        var roundTrip = await svc.GetCategoryAsync(category.Id);
        roundTrip.Should().NotBeNull("admin EditCategory must resolve inactive rows by id");
        roundTrip.Slug.Should().Be(slug);
        roundTrip.IsActive.Should().BeFalse();

        // And the active-only projection must still exclude it.
        var active = await svc.GetActiveCategoriesAsync();
        active.Should().NotContain(c => c.Id == category.Id);
    }

    [HumansFact]
    public async Task GetVenueAsync_Inactive_ReturnsVenue()
    {
        // Same for venues, or EditVenue 404s.
        var svc = Factory.Services.GetRequiredService<IEventManagement>();
        await ((CachingEventService)svc).WarmAllAsync();

        var name = $"itest-inactive-venue-{Guid.NewGuid():N}";
        var venue = new EventVenue
        {
            Id = Guid.NewGuid(),
            Name = name,
            DisplayOrder = await svc.GetNextVenueOrderAsync(),
            IsActive = false,
        };
        await svc.CreateVenueAsync(venue);

        var roundTrip = await svc.GetVenueAsync(venue.Id);
        roundTrip.Should().NotBeNull("admin EditVenue must resolve inactive rows by id");
        roundTrip.Name.Should().Be(name);
        roundTrip.IsActive.Should().BeFalse();

        var active = await svc.GetActiveVenuesAsync();
        active.Should().NotContain(v => v.Id == venue.Id);
    }

    [HumansFact]
    public async Task AdminUpdateAsync_Decorator_UpdatesCachedEvent()
    {
        // An Approved event edited via AdminUpdateAsync stays approved, and the cached projection shows the new values.
        await Factory.OpenEventSubmissionWindowAsync();
        // Events reads the caller itself; moderate and edit as the signed-in Admin, as the page would.
        var adminId = await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);
        Factory.Services.GetRequiredService<IHttpContextAccessor>().HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, adminId.ToString())], "test")),
        };
        var svc = Factory.Services.GetRequiredService<IEventManagement>();
        await ((CachingEventService)svc).WarmAllAsync();

        var category = new EventCategory
        {
            Id = Guid.NewGuid(),
            Name = "Edit-cache cat",
            Slug = $"itest-edit-{Guid.NewGuid():N}",
            IsSensitive = false,
            DisplayOrder = await svc.GetNextCategoryOrderAsync(),
            IsActive = true,
        };
        await svc.CreateCategoryAsync(category);

        var venue = new EventVenue
        {
            Id = Guid.NewGuid(),
            Name = $"itest-edit-venue-{Guid.NewGuid():N}",
            DisplayOrder = await svc.GetNextVenueOrderAsync(),
            IsActive = true,
        };
        await svc.CreateVenueAsync(venue);

        var ev = new Event
        {
            Id = Guid.NewGuid(),
            CampId = null,
            GuideSharedVenueId = venue.Id,
            SubmitterUserId = Guid.NewGuid(),
            CategoryId = category.Id,
            Title = "Original title",
            Description = "Desc",
            StartAt = Instant.FromUtc(2026, 7, 8, 18, 0),
            DurationMinutes = 60,
            Status = EventStatus.Draft,
            SubmittedAt = Instant.FromUtc(2026, 7, 1, 0, 0),
            LastUpdatedAt = Instant.FromUtc(2026, 7, 1, 0, 0),
        };
        await svc.SubmitEventAsync(ev, lifecycleActionUrl: null);
        await svc.ApplyModerationAsync(ev.Id, EventModerationActionType.Approved, null, submitterEditUrl: null);

        (await svc.GetApprovedEventByIdAsync(ev.Id))!.Title.Should().Be("Original title");

        // Mirror the controller: send the edited fields by id; the service edits in place.
        var edit = new EventEdit(
            ev.CategoryId, ev.GuideSharedVenueId, "Edited title", ev.Description, ev.StartAt, ev.DurationMinutes,
            ev.LocationNote, ev.Host, ev.IsRecurring, ev.RecurrenceDays, ev.PriorityRank);
        await svc.AdminUpdateAsync(ev.Id, edit, "fixed typo");

        var loaded = await svc.GetEventForModerationAsync(ev.Id);
        loaded!.Status.Should().Be(EventStatus.Approved);
        var cached = await svc.GetApprovedEventByIdAsync(ev.Id);
        cached.Should().NotBeNull("an edited Approved event stays approved and in the cache");
        cached.Title.Should().Be("Edited title");
    }

    [HumansFact]
    public async Task CategorySlugExistsAsync_InactiveRow_DetectsCollision()
    {
        // The unique index covers inactive rows too, so the cache check must, or INSERT throws DbUpdateException instead
        // of a friendly ModelState message.
        var svc = Factory.Services.GetRequiredService<IEventManagement>();
        await ((CachingEventService)svc).WarmAllAsync();

        var slug = $"itest-slug-collide-{Guid.NewGuid():N}";
        var inactive = new EventCategory
        {
            Id = Guid.NewGuid(),
            Name = "Owns the slug",
            Slug = slug,
            IsSensitive = false,
            DisplayOrder = await svc.GetNextCategoryOrderAsync(),
            IsActive = false,
        };
        await svc.CreateCategoryAsync(inactive);

        var collides = await svc.CategorySlugExistsAsync(slug);
        collides.Should().BeTrue("slug uniqueness must consider inactive rows to match the DB unique index");

        // ExcludeId path still works.
        var collidesExcludingSelf = await svc.CategorySlugExistsAsync(slug, inactive.Id);
        collidesExcludingSelf.Should().BeFalse();
    }
}
