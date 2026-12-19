using System.Globalization;
using Humans.Camps.Contracts;
using Humans.Teams.Contracts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing.Patterns;

namespace Humans.Integration.Tests.Localization;

/// <summary>Bind only actions with a known setup. The template and aliases always come from MVC.</summary>
internal sealed class ScreenExamples(ScreenFixture f, ScreenScenarios s)
{
    internal sealed record Example(string Actor, Audience Audience, params object[] Values)
    {
        public bool IsFile { get; init; }
    }

    private static Example Member(params object[] values) => new("volunteer", Audience.Public, values);
    private static Example Operator(string actor, params object[] values) => new(actor, Audience.Restricted, values);
    private static Example Participant(string actor, params object[] values) => new(actor, Audience.Public, values);
    // A file or image. Reported apart from the translated pages.
    private static Example Download(string actor, params object[] values) => new(actor, Audience.Public, values) { IsFile = true };

    public RouteCandidate? For(ControllerActionDescriptor action)
    {
        if (Find($"{action.ControllerName}/{action.ActionName}") is not { } example)
            return null;

        var template = action.AttributeRouteInfo!.Template!;
        var pattern = RoutePatternFactory.Parse(template);
        // Every sampled parameter is a complete segment. If an action changes shape, leave a gap in the report.
        if (pattern.Parameters.Count != example.Values.Length || pattern.PathSegments.Any(segment => !segment.IsSimple))
            return null;
        var index = 0;
        var url = "/" + string.Join('/', pattern.PathSegments.Select(segment =>
            segment.Parts[0] is RoutePatternLiteralPart literal
                ? literal.Content
                : Uri.EscapeDataString(Convert.ToString(example.Values[index++], CultureInfo.InvariantCulture)!)));
        if (string.Equals(action.ControllerName, "Issues", StringComparison.Ordinal) && !example.IsFile)
            url += "?partial=true";
        return new(url, example.Audience, action.ControllerName, action.ActionName, example.Actor, template, example.IsFile);
    }

    private Example? Find(string key) => key switch
    {
        "SystemRoles/AddRole" or "ProfileEmails/AdminEmails" or "UsersAdmin/AdminDetail"
            or "MemberOutbox/AdminOutbox" or "Google/Human" => Operator("users-admin", f.People["volunteer"]),
        "ConsentReviewQueue/Detail" => Operator("consent-admin", f.People["volunteer"]),
        "ProfileView/ViewProfile" or "ProfileView/Popover" or "FacilitatedMessage/SendMessage" => Member(f.People["coordinator"]),
        "ProfileView/PublicPopover" => Participant("anonymous", f.People["coordinator"]),
        "Calendar/Team" => Member(f.TeamId),
        "Calendar/Event" => Member(s.CalendarId),
        "Calendar/Edit" => Participant("coordinator", s.CalendarId),
        "Calendar/EditOccurrence" => Participant("coordinator", s.CalendarId, s.Occurrence),

        "CampAdmin/RolesDrillDown" => Operator("camps-admin", CampSeedRoles.CampLeadSlug),
        "CampAdmin/EditRole" => Operator("camps-admin", f.LeadRoleId),
        "Camp/Details" => Participant("anonymous", f.Camp),
        "Camp/SeasonDetails" => Participant("anonymous", f.Camp, f.EventId),
        "Camp/Contact" => Member(f.Camp),
        "Camp/Edit" or "Camp/Members" or "Container/Index" or "Events/BarrioSubmit" =>
            Participant("barrio-1-lead", f.Camp),
        "CityPlanning/ContainerMap" or "CityPlanning/PrintContainerPlacements" or "CityPlanning/Containers" =>
            Operator("city-planning", f.EventId),
        "EventsAdmin/EditVenue" => Operator("events-admin", s.VenueId),
        "EventsAdmin/EditCategory" => Operator("events-admin", s.CategoryId),
        "Events/Edit" => Member(s.IndividualId),
        "Events/BarrioEdit" => Participant("barrio-1-lead", f.Camp, s.CampEventId),
        "EventsModeration/Edit" => Operator("events-admin", s.IndividualId),

        "Team/Details" or "Team/Join" => Member(f.Team),
        "Team/EditTeam" => Operator("teams-admin", f.TeamId),
        "TeamAdmin/Members" or "TeamAdmin/EditPage" or "TeamAdmin/EarlyEntry" =>
            Operator("coordinator", f.Team),
        "TeamAdmin/Roles" => Operator("admin", ScreenScenarios.SubTeam),
        "TeamAdmin/Roster" => Operator("board", f.Team),
        "Roles/Owner" => Operator("coordinator", TeamOwner.Kind, f.Team),
        "Roles/Role" => Member(TeamOwner.Kind, f.Team, s.CoordinatorRole),
        "ShiftAdmin/Index" or "ShiftAdmin/EmailTeamRotas" or "Shifts/SummaryTeam" =>
            Operator("shifts-admin", f.Team),
        "ShiftAdmin/EmailRota" or "Shifts/SummaryRota" => Operator("shifts-admin", f.Team, f.RotaId),
        "Tasks/Team" => Member(f.Team),
        "Tasks/Details" => Member(s.TaskId),

        "AdminLegalDocuments/EditLegalDocument" => Operator("board", s.Records.Document),
        "Issues/Detail" => Member(s.Records.Issue),
        "Google/Resource" => Operator("board", s.Records.GroupResource),
        "TeamMessage/SendMessage" => Participant("coordinator", f.TeamId, f.People["volunteer"]),
        "TeamResources/Index" => Operator("teams-admin", f.Team),
        "GovernanceApplications/Details" => Member(s.Records.Application),
        "GovernanceApplications/AdminDetail" or "GovernanceBoardVoting/BoardVotingDetail" =>
            Operator("board", s.Records.Application),
        "DiditFake/Index" => Operator("volunteer", s.FakeSession),
        "Campaign/Edit" => Operator("admin", s.Records.Campaign),
        "Campaign/Detail" => Operator("tickets-admin", s.Records.Campaign),
        "GrantsAdmin/Program" or "GrantsAdmin/Edit" => Operator("admin", s.Records.Grant),
        "StoreAdmin/Edit" => Operator("store-admin", s.Records.Product),
        "Store/Order" => Participant("barrio-1-lead", s.Records.Order),
        "BudgetAdmin/YearDetail" => Operator("finance-admin", s.Records.BudgetYear),
        "BudgetAdmin/CategoryDetail" or "Budget/CategoryDetail" => Operator("finance-admin", s.Records.BudgetCategory),
        "Pleo/Entry" => Operator("finance-admin", ScreenProviders.PleoEntry),
        "Stripe/Transaction" => Operator("finance-admin", ScreenProviders.StripeTransaction),
        "Holded/Entry" => Operator("finance-admin", ScreenRecords.Entry),
        "Holded/Account" => Operator("finance-admin", ScreenRecords.Supplies),
        "Finance/CreditorStatement" => Operator("finance-admin", ScreenRecords.Creditor),
        "PreapprovalsAdmin/Program" or "PreapprovalsAdmin/Edit" => Operator("finance-admin", s.Records.Program),
        "Preapprovals/Program" => Member(s.Records.Program),
        "Expenses/Detail" or "Expenses/Edit" or "Expenses/NewLine" or "Expenses/Iban" => Member(s.Records.Expense),
        "Expenses/LineEdit" or "Expenses/LineProofs" => Member(s.Records.Expense, s.Records.Line),

        "Guide/Document" => Participant("anonymous", "GettingStarted"),
        // Only Board and Admin can inspect the unannounced agenda. No notification or ballot is needed.
        "Governance/Assembly" or "Governance/Results" => Participant("board", s.AssemblyId),
        "Governance/Body" => Member("Board"),
        "GovernanceAssemblyAdmin/Edit" => Operator("admin", s.AssemblyId),
        "GovernanceVotesAdmin/Edit" => Operator("admin", s.MotionId),
        "Cron/Job" => Operator("board", "development-demo-world"),
        "MailerLiteAdmin/Debug" => Operator("admin", "has-ticket"),
        "TicketsSalesAdmin/Order" => Operator("tickets-admin", s.PurchaseId),
        "TicketsSupportAdmin/Ticket" => Operator("tickets-admin", s.PurchaseId, s.TicketId),
        "TicketBuy/Order" => Participant("shifts-admin", s.PurchaseId),
        "TicketsPlatformAdmin/Index" => Operator("tickets-admin", "pretix"),
        "TicketsSalesAdmin/Orders" or "TicketsSupportAdmin/Refunds" or "TicketsSupportAdmin/Resale"
            or "TicketsSupportAdmin/Cancel" or "TicketsSupportAdmin/Companions" or "TicketsSupportAdmin/Report" =>
            Operator("tickets-admin", s.TicketingId),

        "Workgroups/Details" => Member(s.Group),
        "Workgroups/Edit" => Operator("board", s.Group),
        "Workgroups/CreateMeeting" or "Workgroups/AddLogEntry" or "Workgroups/CreateDocument" =>
            Participant("coordinator", s.Group),
        "Workgroups/EditMeeting" => Participant("coordinator", s.Group, s.MeetingId),
        "Workgroups/EditLogEntry" => Participant("coordinator", s.Group, s.LogId),
        "Workgroups/Document" or "Workgroups/EditDocument" => Participant("coordinator", s.Group, s.DocumentId),

        // Any active author can use the builder and preview actions. The operator-only queue is separate.
        "SurveyAdmin/Check" or "SurveyAdmin/CheckResult" or "SurveyAdmin/Edit" or "SurveyAdmin/Translate" or "SurveyAdmin/Preview"
            or "SurveyAdmin/PreviewPage" or "SurveyAdmin/PreviewThankYou" or "SurveyAdmin/PreviewEmail" =>
            Participant("admin", s.DraftSurveyId),
        "SurveyAdmin/Send" => Operator("admin", s.SurveyId),
        "SurveyAdmin/Results" => Participant("admin", s.SurveyId),
        "Survey/Public" or "Survey/PublicPage" or "Survey/PublicThankYou" => Participant("anonymous", "screen-poll"),

        "AdminAgent/ConversationPrompt" => Operator("board", s.States.Conversation),
        "Agent/Conversation" or "Agent/ConversationDetail" => Member(s.States.Conversation),
        // The Board persona is on the second assembly's roster. One motion is open, the other closed.
        "GovernanceVotes/Item" => Participant("board", s.States.VotingAssembly, s.States.OpenVote),
        "GovernanceVotes/Summary" => Participant("board", s.States.VotingAssembly),
        "GovernanceVotesAdmin/Peek" => Operator("admin", s.States.OpenVote),
        "GovernanceVotes/Details" => Member(s.States.OpenVote),
        "GovernanceVotes/Results" => Member(s.States.ClosedVote),
        "TicketBuy/Resale" => Participant("board", s.States.ResaleToken),

        "Expenses/Attachment" or "Expenses/AttachmentView" => Download("volunteer", s.States.Attachment),
        "Issues/Screenshot" => Download("volunteer", s.Records.Issue),
        "Pleo/Receipt" => Download("finance-admin", ScreenProviders.PleoEntry, ScreenProviders.PleoReceipt),
        "Store/InvoicePdf" => Download("barrio-1-lead", s.Records.Order),
        "TicketCode/Code" => Download("anonymous", s.States.CodeToken),
        "GovernanceVotes/ResultsCsv" => Download("volunteer", s.States.ClosedVote),
        _ => null,
    };
}
