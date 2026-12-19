using Humans.Governance.Contracts;
using Humans.Base.Demo;
using Humans.Base.Interfaces;
using Humans.Governance.Domain;
using Humans.Governance.Services.Dtos;
using NodaTime;

namespace Humans.Governance.Services.Demo;

/// <summary>
/// A General Assembly sixteen days out on a video call (its place is the meeting link), with four
/// agenda items in order: the Secretary election (1 seat), the Vocales election (2 seats; two of its
/// four candidates also stand for Secretary, so the chain matters), a budget motion (simple majority)
/// and a statutes amendment (two-thirds). The candidates' labels are made up; each is linked to a
/// demo cast member, so the ballot and results show the member's hover card.
/// Left unannounced: announcing emails the host's real Asociados and Board, so an Admin presses
/// Announce when they want to see the member view and the email.
/// Also one submitted Asociado application from a cast member, with two membership criteria ticked, waiting for
/// the Board's votes.
/// </summary>
internal sealed class GovernanceDemoStory(
    IAssemblyVoteService votes, ApplicationDecisionService applications, IOrgTimeZone orgTimeZone, IClock clock)
    : IDemoStory
{
    private const string AssemblyKey = "governance:assembly";
    private const string ApplicationKey = "governance:application";
    private const int ApplicantCastNumber = 40;
    private const string ItemKeyPrefix = "governance:item:";

    private static readonly DemoStoryKey StoryKey = new("governance");

    public DemoStoryKey Key => StoryKey;

    public IReadOnlyList<DemoStoryKey> After => [DemoCast.StoryKey];

    public async Task TellAsync(IDemoWorld world, CancellationToken ct)
    {
        var startsAt = clock.GetCurrentInstant().InZone(orgTimeZone.Zone).Date.PlusDays(16)
            .At(new LocalTime(18, 0)).InZoneLeniently(orgTimeZone.Zone).ToInstant();

        var assemblyId = await world.EnsureAsync(
            AssemblyKey,
            async (id, token) => await votes.GetAssemblyDraftAsync(id, token) is not null,
            async (_, token) => await votes.CreateAssemblyAsync(
                new GeneralAssemblyDraft(startsAt, "https://meet.example.org/nobodies-general-assembly", new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["en"] = "The call opens at 17:45. First call at 18:00, second call at 18:30.",
                    ["es"] = "La llamada se abre a las 17:45. Primera convocatoria a las 18:00, segunda a las 18:30.",
                }),
                world.ActorUserId, token)
                ?? throw new InvalidOperationException("Could not make the demo General Assembly."),
            ct);

        // The first cast members, one per candidate key: the same person under the same key in both elections.
        var crowd = await world.MadeAsync(DemoCast.HumanKeyPrefix, ct);
        var people = Names.Keys.Order(StringComparer.Ordinal)
            .Select((key, i) => (Key: key, Id: crowd.GetValueOrDefault(DemoCast.HumanKey(i + 1))))
            .Where(p => p.Id != Guid.Empty)
            .ToDictionary(p => p.Key, p => p.Id, StringComparer.Ordinal);

        var order = 0;
        foreach (var item in Items(people))
        {
            order++;
            await world.EnsureAsync(
                ItemKeyPrefix + item.Slug,
                async (id, token) => await votes.GetDraftAsync(id, token) is not null,
                async (_, token) => (await votes.CreateDraftAsync(
                    new AssemblyVoteDraft(
                        item.Title, item.Text, "en", null, item.Kind, item.Majority,
                        IndicativeAudience.None, BallotDisclosure.BoardOnly, null,
                        startsAt.Plus(Duration.FromHours(3)), item.Options, assemblyId, order, item.Seats),
                    world.ActorUserId, token)).VoteId
                    ?? throw new InvalidOperationException($"Could not make the demo agenda item '{item.Slug}'."),
                ct);
        }

        var applicantId = crowd.GetValueOrDefault(DemoCast.HumanKey(ApplicantCastNumber));
        if (applicantId != Guid.Empty)
        {
            await world.EnsureAsync(
                ApplicationKey,
                async (id, token) => await applications.GetApplicationDetailAsync(id, token) is not null,
                async (_, token) => (await applications.SubmitAsync(
                    applicantId, MembershipTier.Asociado,
                    "I have led our barrio's build for three seasons and want a say in how the association grows.",
                    null, "Rebuilt the barrio's shade structure and trained its build crew.",
                    "Asociados vote at the General Assembly and elect the Board; I want to carry that responsibility.",
                    AsociadoCriteria.EventLead | AsociadoCriteria.SustainedRole, "en", token)).ApplicationId
                    ?? throw new InvalidOperationException("Could not submit the demo Asociado application."),
                ct);
        }

        world.Report("governance: one General Assembly with four agenda items, not announced. Announce it from Admin > General Assemblies to email the real Asociados and Board.");
        world.Report("governance: one submitted Asociado application, in Board Voting.");
    }

    public async Task RetireAsync(IDemoWorld world, CancellationToken ct)
    {
        foreach (var (key, applicationId) in await world.MadeAsync(ApplicationKey, ct))
        {
            var application = await applications.GetApplicationDetailAsync(applicationId, ct);
            if (application is null || application.Status == ApplicationStatus.Withdrawn
                || (await applications.WithdrawAsync(applicationId, application.UserId, ct)).Success)
                await world.MarkRetiredAsync(key, ct);
            else
                await world.MarkLeftBehindAsync(key, "Decided by the Board, so it is part of the record.", ct);
        }

        foreach (var (key, voteId) in await world.MadeAsync(ItemKeyPrefix, ct))
        {
            var result = await votes.DeleteDraftAsync(voteId, world.ActorUserId, ct);
            if (result is AssemblyVoteActionResult.Ok or AssemblyVoteActionResult.NotFound)
                await world.MarkRetiredAsync(key, ct);
            else
                await world.MarkLeftBehindAsync(key, "Opened as a vote, so it is part of the record.", ct);
        }

        foreach (var (key, assemblyId) in await world.MadeAsync(AssemblyKey, ct))
        {
            var result = await votes.DeleteAssemblyAsync(assemblyId, world.ActorUserId, ct);
            if (result is AssemblyVoteActionResult.Ok or AssemblyVoteActionResult.NotFound)
                await world.MarkRetiredAsync(key, ct);
            else
                await world.MarkLeftBehindAsync(key, "An opened vote still sits on its agenda.", ct);
        }
    }

    private static IEnumerable<AgendaItemSpec> Items(IReadOnlyDictionary<string, Guid> people) =>
    [
        new("secretary", AssemblyVoteKind.RankedChoice, RequiredMajority.Simple,
            Localized("Election of the Secretary", "Elección de la Secretaría"),
            Localized("The Asociados elect the Secretary of the Board. Rank the candidates you support.",
                "Los Asociados eligen la Secretaría de la Junta. Ordena las candidaturas que apoyas."),
            Candidates(people, "ana", "ben", "carla"), Seats: 1),
        new("vocales", AssemblyVoteKind.RankedChoice, RequiredMajority.Simple,
            Localized("Election of two Vocales", "Elección de dos Vocales"),
            Localized("The Asociados elect two Vocales. Whoever is elected Secretary cannot also take a Vocal seat.",
                "Los Asociados eligen dos Vocales. Quien salga elegido Secretaría no puede ocupar también una vocalía."),
            Candidates(people, "ben", "carla", "dani", "eli"), Seats: 2),
        new("budget", AssemblyVoteKind.YesNo, RequiredMajority.Simple,
            Localized("Approval of the budget", "Aprobación del presupuesto"),
            Localized("The Board proposes the budget for the coming year. See the linked spreadsheet.",
                "La Junta propone el presupuesto del próximo año. Consulta la hoja enlazada.")),
        new("statutes", AssemblyVoteKind.YesNo, RequiredMajority.TwoThirds,
            Localized("Amendment of the statutes", "Modificación de los estatutos"),
            Localized("Amend article 12 so that assemblies may be held online. The full wording is in the linked pull request.",
                "Modificar el artículo 12 para que las asambleas puedan celebrarse en línea. El texto completo está en la propuesta enlazada.")),
    ];

    private static Dictionary<string, string> Localized(string en, string es) =>
        new(StringComparer.OrdinalIgnoreCase) { ["en"] = en, ["es"] = es };

    /// <summary>Same key in two items = same person: the chain leaves an earlier winner out.</summary>
    private static IReadOnlyList<AssemblyVoteDraftOption> Candidates(
        IReadOnlyDictionary<string, Guid> people, params string[] keys) =>
        [.. keys.Select((key, i) => new AssemblyVoteDraftOption(
            key, i, Localized(Names[key], Names[key]), people.TryGetValue(key, out var id) ? id : null,
            string.Equals(key, "carla", StringComparison.Ordinal) ? "https://example.org/candidates/carla" : null))];

    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["ana"] = "Ana Ruiz",
        ["ben"] = "Ben Okafor",
        ["carla"] = "Carla Vidal",
        ["dani"] = "Dani Moreau",
        ["eli"] = "Eli Sanz",
    };

    private sealed record AgendaItemSpec(
        string Slug,
        AssemblyVoteKind Kind,
        RequiredMajority Majority,
        Dictionary<string, string> Title,
        Dictionary<string, string> Text,
        IReadOnlyList<AssemblyVoteDraftOption>? Options = null,
        int? Seats = null)
    {
        public IReadOnlyList<AssemblyVoteDraftOption> Options { get; } = Options ?? [];
    }
}
