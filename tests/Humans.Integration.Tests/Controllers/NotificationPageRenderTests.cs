using System.Net;
using AwesomeAssertions;
using Humans.Integration.Tests.Infrastructure;
using Humans.Notifications.Contracts;
using Humans.Notifications.Data;
using Humans.Notifications.Domain;
using Humans.Shifts;
using Humans.Teams;
using Humans.Workgroups.Data;
using Humans.Workgroups.Domain;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;

namespace Humans.Integration.Tests.Controllers;

/// <summary>Renders every Notifications surface through the real app.</summary>
/// <remarks>
/// Failures render as a 200 with degraded content: a mis-bound key renders as its name, and only Spanish proves the
/// satellites ship. The bell is internal and rendered from Shell's layouts: a discovery miss throws loudly, but the
/// bell binding the wrong resource set does not, which the aria-label checks cover.
/// </remarks>
public class NotificationPageRenderTests(HumansTestDatabase database) : IntegrationTestBase(database)
{
    private const string ActionableTitle = "Two shifts still need cover on Thursday";
    private const string InformationalTitle = "You were added to the Geeks team";

    /// <summary>
    /// Written straight to the context: no caching decorator fronts the inbox service. Without rows the inbox renders
    /// its empty state and most keys never show.
    /// </summary>
    private async Task SeedNotificationsAsync(Guid userId, CancellationToken ct)
    {
        var now = SystemClock.Instance.GetCurrentInstant();
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationsDbContext>();

        foreach (var (title, cls, source) in new[]
                 {
                     (ActionableTitle, NotificationClass.Actionable, ShiftsNotificationSources.ShiftCoverageGap.Name),
                     (InformationalTitle, NotificationClass.Informational, TeamsNotificationSources.TeamMemberAdded.Name),
                 })
        {
            var id = Guid.NewGuid();
            var notification = new Notification
            {
                Id = id,
                Title = title,
                Priority = NotificationPriority.Normal,
                Source = source,
                Class = cls,
                CreatedAt = now,
            };
            notification.Recipients.Add(new NotificationRecipient { NotificationId = id, UserId = userId });
            db.Notifications.Add(notification);
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task SeedAdminInboxAsync()
    {
        var userId = await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);
        await SeedNotificationsAsync(userId, CancellationToken.None);
    }

    [HumansFact(Timeout = 120000)]
    public async Task Admin_UnstaffedGroup_AppearsOnlyInProblems()
    {
        await SeedAdminInboxAsync();
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WorkgroupsDbContext>();
        var now = SystemClock.Instance.GetCurrentInstant();
        db.Workgroups.Add(new Workgroup
        {
            Id = Guid.NewGuid(),
            Name = "Assembly logistics",
            Slug = "assembly-logistics",
            Status = WorkgroupStatus.Active,
            AppliedAt = now,
            RegisteredAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        });
        await db.SaveChangesAsync();

        var dashboard = await Client.GetStringAsync("/Admin");
        dashboard.Should().Contain("Assembly logistics has no coordinator.").And.Contain("/Workgroups/assembly-logistics");
        var inbox = await Client.GetStringAsync("/Notifications");
        inbox.Should().NotContain("Assembly logistics");
        var popup = await Client.GetStringAsync("/Notifications/Popup");
        popup.Should().NotContain("Assembly logistics");
        popup.Should().NotContain("Some items could not be checked.");
    }

    [HumansFact(Timeout = 120000)]
    public async Task MarkAllRead_FilteredResults_LeaveLaterArrivalsUnread()
    {
        var user = await Factory.SignInAsFullyOnboardedAsync(Client, DevPersona.Admin);
        await SeedNotificationsAsync(user, CancellationToken.None);
        var html = await Client.GetStringAsync("/Notifications?search=Geeks");
        html.Should().Contain("Mark results read").And.NotContain("Mark all as read");
        var token = ExtractAntiForgeryToken(html);
        token.Should().NotBeNullOrEmpty();
        var id = RenderedIds(html).Should().ContainSingle().Which;
        var get = await Client.GetAsync($"/Notifications/ClickThrough/{id}");
        get.IsSuccessStatusCode.Should().BeFalse();
        (await Client.GetStringAsync("/Notifications/Popup")).Should().Contain(id);

        await SeedNotificationsAsync(user, CancellationToken.None);
        var response = await Client.PostAsync("/Notifications/MarkAllRead", new FormUrlEncodedContent(
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["__RequestVerificationToken"] = token!,
                ["selectedIds"] = id,
            }));
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var popup = await Client.GetStringAsync("/Notifications/Popup");
        popup.Should().NotContain(id).And.Contain(InformationalTitle);
        popup.Should().Contain("You were assigned the Admin system role", "the filter must leave unrelated personal news unread");
        popup.Should().Contain("notificationPopupBadge").And.Contain("notification-badge-danger\">2</span>");
        (await Client.GetStringAsync("/Notifications?tab=history")).Should().Contain(id);
    }

    private static List<string> RenderedIds(string html) =>
        System.Text.RegularExpressions.Regex.Matches(html, "name=\"selectedIds\" value=\"(?<id>[a-f0-9-]+)\"",
            System.Text.RegularExpressions.RegexOptions.NonBacktracking | System.Text.RegularExpressions.RegexOptions.ExplicitCapture)
            .Select(match => match.Groups["id"].Value).ToList();

    [HumansFact(Timeout = 120000)]
    public async Task MarkAllRead_AllRenderedItems_ClearsBell()
    {
        await SeedAdminInboxAsync();
        var popup = await Client.GetStringAsync("/Notifications/Popup");
        var fields = RenderedIds(popup).Select(id => new KeyValuePair<string, string>("selectedIds", id)).ToList();
        fields.Should().NotBeEmpty();
        fields.Add(new("__RequestVerificationToken", ExtractAntiForgeryToken(popup)!));
        var response = await Client.PostAsync("/Notifications/MarkAllRead", new FormUrlEncodedContent(fields));
        response.StatusCode.Should().Be(HttpStatusCode.Redirect);

        var refreshed = await Client.GetStringAsync("/Notifications/Popup");
        refreshed.Should().Contain("No unread notifications.").And.NotContain("notification-badge-danger");
        var page = await Client.GetStringAsync("/Notifications");
        page.Should().Contain("notificationBellBtn").And.NotContain("notification-badge-danger");
    }

    [HumansFact(Timeout = 120000)]
    public async Task Inbox_Renders_NoRawKeys()
    {
        await SeedAdminInboxAsync();

        var response = await Client.GetAsync("/Notifications?tab=unread");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var html = await response.Content.ReadAsStringAsync();

        html.Should().NotContain("Notifications_", "GET /Notifications rendered a raw resource key");

        html.Should().Contain("All notifications");        // Notifications_PageTitle
        html.Should().Contain("My work");
        html.Should().Contain("Search notifications...");  // Notifications_SearchPlaceholder
        html.Should().NotContain(ActionableTitle, "a legacy prompt without live work must stay hidden");
        html.Should().Contain(InformationalTitle);
    }

    [HumansFact(Timeout = 120000)]
    public async Task BellPopup_Renders_OwnCopy()
    {
        // The bell dropdown's partial has its own localizer bindings and row partial, so a _ViewImports gap shows here
        // only.
        await SeedAdminInboxAsync();

        var response = await Client.GetAsync("/Notifications/Popup");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var html = await response.Content.ReadAsStringAsync();

        html.Should().NotContain("Notifications_", "the popup partial rendered a raw resource key");
        html.Should().Contain("My work").And.Contain(InformationalTitle);
        html.Should().NotContain(ActionableTitle, "a legacy prompt without live work must stay hidden");
    }

    [HumansFact(Timeout = 120000)]
    public async Task Bell_ShellLayout_IsRendered()
    {
        // Without SectionViewComponentFeatureProvider the bell throws in _Layout and this Shell page 500s. The
        // hidden bell name proves it resolved the section's resource set.
        await SeedAdminInboxAsync();

        var response = await Client.GetAsync("/Teams");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var html = await response.Content.ReadAsStringAsync();

        html.Should().Contain("id=\"notificationBellWrapper\"", "the bell component did not render");
        html.Should().Contain("<span class=\"visually-hidden\">Notifications</span>");
        html.Should().NotContain("Notifications_Bell_AriaLabel");
        html.Should().NotContain("Notifications_Popup_AriaLabel");
    }

    [HumansFact(Timeout = 120000)]
    public async Task NotificationPages_Spanish_UseSatelliteAssemblies()
    {
        // The neutral set is embedded in the main assembly and fallback is silent, so only Spanish proves the
        // satellites. HtmlEncoder escapes non-ASCII, so the checks stay on ASCII runs.
        await SeedAdminInboxAsync();

        // Accept-Language doesn't reach a signed-in user: the PreferredLanguage provider short-circuits the chain. Switch
        // the way the UI does.
        var switcherPage = await (await Client.GetAsync("/Notifications")).Content.ReadAsStringAsync();
        var token = ExtractAntiForgeryToken(switcherPage);
        token.Should().NotBeNullOrEmpty();
        await Client.PostAsync("/Language/SetLanguage", new FormUrlEncodedContent(
            [
                new KeyValuePair<string, string>("__RequestVerificationToken", token),
                new KeyValuePair<string, string>("culture", "es"),
            ]));

        var response = await Client.GetAsync("/Notifications?tab=unread");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await response.Content.ReadAsStringAsync();

        html.Should().Contain("Todas las notificaciones");   // Notifications_PageTitle
        html.Should().Contain("Buscar notificaciones");      // Notifications_SearchPlaceholder
        html.Should().Contain("Mi trabajo");
        html.Should().NotContain("All notifications");
        html.Should().NotContain("Notifications_");
    }

    private static string? ExtractAntiForgeryToken(string html)
    {
        var match = System.Text.RegularExpressions.Regex.Match(
            html,
            "name=\"__RequestVerificationToken\"[^>]{0,200}value=\"(?<token>[^\"]+)\"",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase
                | System.Text.RegularExpressions.RegexOptions.ExplicitCapture,
            TimeSpan.FromSeconds(2));
        return match.Success ? match.Groups["token"].Value : null;
    }
}
