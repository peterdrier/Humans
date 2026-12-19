using System.Net;
using AngleSharp.Html.Parser;
using Humans.Base.Extensions;
using Humans.Didit.Contracts;
using Humans.Events.Domain;
using Humans.Events.Services;
using Humans.Google.Contracts;
using Humans.Google.Services.Workspace;
using Humans.Governance.Domain;
using Humans.Governance.Services;
using Humans.Governance.Services.Dtos;
using Humans.Tickets.Services.Checkout;
using Humans.Integration.Tests.Infrastructure;
using Humans.Roles.Contracts;
using Humans.Teams.Contracts;
using Humans.Workgroups.Domain;
using Humans.Workgroups.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NodaTime;
using NSubstitute;

namespace Humans.Integration.Tests.Localization;

/// <summary>Related screens share real records. All form submissions go through the signed-in test host.</summary>
internal sealed record ScreenScenarios(
    string CoordinatorRole, Guid CalendarId, string Occurrence, Guid TaskId,
    Guid CategoryId, Guid VenueId, Guid IndividualId, Guid CampEventId,
    string Group, Guid MeetingId, Guid LogId, Guid DocumentId, Guid SurveyId, Guid DraftSurveyId,
    Guid TicketingId, Guid PurchaseId, Guid TicketId, Guid AssemblyId, Guid MotionId,
    string FakeSession, ScreenRecords Records, ScreenStates States)
{
    internal const string SubTeam = "dev-test-subteam";

    public static void Configure(IServiceCollection services)
    {
        ScreenProviders.Configure(services);
        ScreenRecords.Configure(services);
        ScreenStates.Configure(services);
        // Workgroups checks the root before registration. No Drive client, folder or sync outside this factory.
        var drive = Substitute.For<IGoogleSyncService>();
        drive.IsFolderReachableAsync("screen-root", Arg.Any<CancellationToken>()).Returns(true);
        var write = Substitute.For<IGoogleSyncWrite>();
        write.EnsureTeamGroupAsync(Arg.Any<Guid>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(GroupLinkResult.Ok());
        // The group lookup and its canonical URL are supplied locally. No Google connection or delivery.
        var resources = Substitute.For<ITeamResourceGoogleClient>();
        resources.LookupGroupAsync(ScreenRecords.GroupAddress, Arg.Any<CancellationToken>()).Returns(
            new GroupLookupResult(new ResolvedGroup("screen-group", ScreenRecords.GroupAddress, "Screen helpers",
                $"https://groups.google.com/a/{Humans.Base.Constants.DomainConstants.GoogleGroupDomain}/g/screen-helpers"), null));
        resources.GetServiceAccountEmailAsync(Arg.Any<CancellationToken>()).Returns("stub@example.invalid");
        services.RemoveAll<ITeamResourceGoogleClient>();
        services.AddSingleton(resources);
        write.CreateSubfolderAsync("screen-root", Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("screen-folder");
        services.RemoveAll<IGoogleSyncService>();
        services.RemoveAll<IGoogleSyncWrite>();
        services.AddSingleton(drive);
        services.AddSingleton(write);
    }

    public static async Task<ScreenScenarios> CreateAsync(HumansWebApplicationFactory factory, ScreenFixture fixture)
    {
        using var scope = factory.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var now = sp.GetRequiredService<IClock>().GetCurrentInstant();
        var day = now.InUtc().Date.PlusDays(7).ToInvariantDate();
        var role = (await sp.GetRequiredService<IRoleService>().GetRolesAsync())
            .Single(r => r.Owner == TeamOwner.Of(fixture.TeamId) && r.IsCoordinator);

        using var admin = await ScreenForms.SignInAsync(factory, "admin");
        using var coordinator = await ScreenForms.SignInAsync(factory, "coordinator");
        await coordinator.PostAsync($"/Teams/{fixture.Team}/EditPage",
            ("TeamId", fixture.TeamId.ToString()), ("TeamName", "Dev Test Department"),
            ("PageContent", "Screen team page"), ("IsPublicPage", "true"), ("ShowCoordinatorsOnPublicPage", "true"));
        // The parent already uses Roles and redirects. A role on the member-only sub-team
        // exercises the still-supported legacy editor through its own creation form.
        await admin.PostAsync($"/Teams/{SubTeam}/Roles/Create", ("Name", "Screen helper"),
            ("SlotCount", "1"), ("SortOrder", "10"), ("IsPublic", "true"), ("Period", "YearRound"),
            ("Priorities[0]", "None"));
        var task = await coordinator.PostAsync($"/Tasks/Team/{fixture.Team}/Add",
            ("TeamId", fixture.TeamId.ToString()), ("Title", "Screen task"), ("Priority", "Important"),
            ("StartRelative", "false"), ("DueRelative", "false"), ("SlotCount", "1"),
            ("NeedsApproval", "false"), ("IsHidden", "false"));
        var calendar = await coordinator.PostAsync("/Calendar/Event/Create",
            ("Title", "Screen calendar"), ("OwningTeamId", fixture.TeamId.ToString()),
            ("IsAllDay", "true"), ("IsRecurring", "true"), ("TimeZoneId", "Europe/Madrid"),
            ("RecurrenceRule", "FREQ=WEEKLY;COUNT=3"), ("StartDate", day), ("EndDate", day));

        var guide = sp.GetRequiredService<IEventManagement>();
        var local = now.InZone(DateTimeZoneProviders.Tzdb["Europe/Madrid"]).LocalDateTime;
        if (!await guide.SaveGuideSettingsAsync(null, fixture.EventId, local.PlusDays(-1), local.PlusDays(30), local.PlusDays(60), 5))
            throw new InvalidOperationException("The guide submission window did not open.");
        var category = new EventCategory { Id = Guid.NewGuid(), Name = "Screen events", Slug = "screen-events" };
        var venue = new EventVenue { Id = Guid.NewGuid(), Name = "Screen tent" };
        await guide.CreateCategoryAsync(category);
        await guide.CreateVenueAsync(venue);
        var camp = await sp.GetRequiredService<Camps.Contracts.ICampService>().GetCampBySlugAsync(fixture.Camp);
        var individual = await SubmitAsync(null, fixture.People["volunteer"], "Screen workshop");
        var campEvent = await SubmitAsync(camp!.Id, fixture.People["barrio-1-lead"], "Screen camp event");

        async Task<Guid> SubmitAsync(Guid? campId, Guid submitter, string title)
        {
            var item = new Event
            {
                Id = Guid.NewGuid(),
                CategoryId = category.Id,
                SubmitterUserId = submitter,
                CampId = campId,
                GuideSharedVenueId = campId is null ? venue.Id : null,
                Title = title,
                Description = "Synthetic gathering",
                StartAt = now + Duration.FromDays(91),
                DurationMinutes = 60,
            };
            var result = await guide.SubmitEventAsync(item);
            if (result.ErrorKey is { } error)
                throw new InvalidOperationException(error);
            return item.Id;
        }

        await admin.PostAsync("/Workgroups/Admin/Settings", ("RootDriveFolderId", "screen-root"));
        var application = await coordinator.PostAsync("/Workgroups/Apply",
            ("Name", "Screen circle"), ("Purpose", "Compare layouts"), ("Deliverable", "Field notes"),
            ("DeliverableKind", "Report"), ("Audience", "Community"), ("IsSensitive", "false"));
        var groups = sp.GetRequiredService<IWorkgroupService>();
        var group = await groups.GetBySlugAsync(application.Split('/').Last())
            ?? throw new InvalidOperationException("Workgroup application did not create a group.");
        await admin.PostAsync($"/Workgroups/Admin/{group.Id}/Register");
        var path = $"/Workgroups/{group.Slug}";
        await coordinator.PostAsync(path + "/Meetings/Save",
            ("Title", "Screen meeting"), ("StartDate", day), ("EndDate", day),
            ("StartTime", "13:00"), ("EndTime", "14:00"), ("TimeZoneId", "Europe/Madrid"),
            ("IsRecurring", "false"), ("IsPublic", "true"));
        await coordinator.PostAsync(path + "/Log/Save", ("Title", "Screen update"),
            ("Body", "A test entry"), ("Kind", "Update"), ("OccurredOn", now.InUtc().Date.ToInvariantDate()));
        await coordinator.PostAsync(path + "/Documents/Save",
            ("Title", "Screen draft"), ("Kind", "Other"), ("Body", "Sample document"));
        var active = await groups.GetByIdAsync(group.Id) ?? throw new InvalidOperationException("Workgroup missing.");

        async Task<Guid> PollAsync(string suffix)
        {
            var survey = await admin.PostAsync("/Survey/Admin/Save", ("Title[en]", "Screen poll" + suffix),
            ("Intro[en]", "Screen introduction"), ("ThankYou[en]", "Screen thanks"),
            ("DefaultCulture", "en"), ("PublicSlug", "screen-poll" + suffix), ("AllowAnonymous", "true"),
            ("IsAsociadoVote", "false"), ("Questions[0].PageNumber", "1"), ("Questions[0].Type", "ShortText"),
            ("Questions[0].Prompt[en]", "Screen question"), ("Questions[0].ShowIfCombine", "All"),
            ("Questions[0].RankedAllowEqualRanks", "true"), ("Questions[0].RankedAllowReject", "false"));
            return Guid.Parse(survey.Split('/').Last());
        }
        var draft = await PollAsync("-draft");
        var surveyId = await PollAsync("");
        await admin.PostAsync($"/Survey/Admin/Open/{surveyId}");

        await admin.PostAsync("/Tickets/Admin/Sales/Edit", ("EventSettingsId", fixture.EventId.ToString()),
            ("PlatformKey", ScreenProviders.Platform), ("Mode", "Open"), ("Capacity", "50"), ("TicketVatPercent", "10"),
            ("Waves[0].Name", "Screen entry"), ("Waves[0].EndsOn", day), ("Waves[0].Price", "0"),
            ("Resale", "QueueAndDirected"), ("PartnerTickets", "false"), ("Donations", "false"),
            ("MailingListOptIn", "false"), ("CompanionTickets", "false"));
        var ticketing = (await sp.GetRequiredService<ITicketCheckoutService>().ListTicketingSettingsAsync())
            .Single(row => row.EventSettingsId == fixture.EventId);
        var purchase = await ScreenProviders.ImportAsync(sp, ticketing.Id, fixture);
        var votes = sp.GetRequiredService<IAssemblyVoteService>();
        var starts = now + Duration.FromDays(20);
        var notes = new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Synthetic meeting notes" };
        var assembly = await votes.CreateAssemblyAsync(
            new GeneralAssemblyDraft(starts, "Test hall", notes), fixture.People["admin"])
            ?? throw new InvalidOperationException("The assembly draft was refused.");
        var title = new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Screen motion" };
        var motion = await votes.CreateDraftAsync(new AssemblyVoteDraft(
            title, notes, "en", null, AssemblyVoteKind.YesNo, RequiredMajority.Simple,
            IndicativeAudience.None, BallotDisclosure.BoardOnly, null, starts + Duration.FromHours(3),
            [], assembly, 1), fixture.People["admin"]);
        var session = await sp.GetRequiredService<IDiditService>().StartAsync(
            new DiditSessionRequest(fixture.People["volunteer"], "Screen", "Visitor", new Uri("http://127.0.0.1/"), "en"));
        var records = await ScreenRecords.CreateAsync(factory, fixture, admin, day);
        return new(role.Slug, Guid.Parse(calendar.Split('/').Last()), day, Guid.Parse(task.Split('/').Last()),
            category.Id, venue.Id, individual, campEvent, group.Slug, active.Meetings.Single().Id,
            active.LogEntries.Single(e => e.Kind == WorkgroupLogKind.Update).Id, active.Documents.Single().Id,
            surveyId, draft, ticketing.Id, purchase.Order, purchase.Ticket, assembly, motion.VoteId ?? throw new InvalidOperationException("The motion draft was refused."),
            session.SessionId, records, await ScreenStates.CreateAsync(factory, fixture, admin, records, ticketing.Id, assembly));
    }
}

internal sealed class ScreenForms(HttpClient client, string token) : IDisposable
{
    private const string Token = "__RequestVerificationToken";

    public static async Task<ScreenForms> SignInAsync(HumansWebApplicationFactory factory, string slug)
    {
        var client = ScreenFixture.Client(factory);
        try
        {
            using var login = await client.GetAsync($"/dev/login/{slug}");
            if (login.StatusCode != HttpStatusCode.Redirect)
                throw new InvalidOperationException($"Failed to log in {slug}.");
            var html = await client.GetStringAsync("/Profile/Me");
            using var document = await new HtmlParser().ParseDocumentAsync(html);
            var token = document.QuerySelector($"input[name={Token}]")?.GetAttribute("value")
                ?? throw new InvalidOperationException($"Missing antiforgery token for {slug}.");
            return new(client, token);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public Task<string> GetStringAsync(string path) => client.GetStringAsync(path);

    public async Task<string> PostAsync(string path, params (string Key, string Value)[] values)
    {
        using var body = new FormUrlEncodedContent(values.Append((Token, token))
            .Select(pair => KeyValuePair.Create(pair.Item1, pair.Item2)));
        return await SubmitAsync(path, body);
    }

    /// <summary>A multipart form with one uploaded file, as the browser sends an upload.</summary>
    public async Task<string> UploadAsync(string path, string field, ScreenFile file, params (string Key, string Value)[] values)
    {
        using var body = new MultipartFormDataContent();
        foreach (var (key, value) in values.Append((Token, token)))
            body.Add(new StringContent(value), key);
        var content = new ByteArrayContent(file.Bytes);
        content.Headers.ContentType = new(file.ContentType);
        body.Add(content, field, file.Name);
        return await SubmitAsync(path, body);
    }

    private async Task<string> SubmitAsync(string path, HttpContent body)
    {
        using var response = await client.PostAsync(path, body);
        if (response.StatusCode == HttpStatusCode.Redirect && response.Headers.Location is { } location
            && !location.OriginalString.Contains("/Account/", StringComparison.OrdinalIgnoreCase))
            return location.OriginalString;

        using var document = await new HtmlParser().ParseDocumentAsync(await response.Content.ReadAsStringAsync());
        var errors = document.QuerySelectorAll(".field-validation-error,.validation-summary-errors,.alert-danger");
        throw new InvalidOperationException($"Screen setup failed at {path} ({response.StatusCode}): "
            + string.Join(' ', errors.Select(e => e.TextContent.Trim())));
    }

    public void Dispose() => client.Dispose();
}
