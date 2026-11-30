using Humans.Base.Demo;
using Humans.Base.Interfaces;
using Humans.Governance.Domain;
using Humans.Governance.Services.Dtos;
using NodaTime;

namespace Humans.Governance.Services.Demo;

/// <summary>
/// A General Assembly sixteen days out on a video call (its place is the meeting link), with three
/// agenda items in order: a Board election with no candidates yet, a budget motion (simple majority)
/// and a statutes amendment (two-thirds).
/// Left unannounced: announcing emails the host's real Asociados and Board, so an Admin presses
/// Announce when they want to see the member view and the email.
/// </summary>
internal sealed class GovernanceDemoStory(IAssemblyVoteService votes, IOrgTimeZone orgTimeZone, IClock clock) : IDemoStory
{
    private const string AssemblyKey = "governance:assembly";
    private const string ItemKeyPrefix = "governance:item:";

    private static readonly DemoStoryKey StoryKey = new("governance");

    public DemoStoryKey Key => StoryKey;

    public IReadOnlyList<DemoStoryKey> After => [];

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

        var order = 0;
        foreach (var item in Items())
        {
            order++;
            await world.EnsureAsync(
                ItemKeyPrefix + item.Slug,
                async (id, token) => await votes.GetDraftAsync(id, token) is not null,
                async (_, token) => await votes.CreateDraftAsync(
                    new AssemblyVoteDraft(
                        item.Title, item.Text, "en", null, item.Kind, item.Majority,
                        IndicativeAudience.None, BallotDisclosure.BoardOnly, null,
                        startsAt.Plus(Duration.FromHours(3)), [], assemblyId, order),
                    world.ActorUserId, token)
                    ?? throw new InvalidOperationException($"Could not make the demo agenda item '{item.Slug}'."),
                ct);
        }

        world.Report("governance: one General Assembly with three agenda items, not announced. Announce it from Admin > General Assemblies to email the real Asociados and Board.");
    }

    public async Task RetireAsync(IDemoWorld world, CancellationToken ct)
    {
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

    private static IEnumerable<AgendaItemSpec> Items() =>
    [
        new("election", AssemblyVoteKind.RankedChoice, RequiredMajority.Simple,
            Text("Election of the Board: 1 Secretary and 2 Vocales", "Elección de la Junta: 1 Secretaría y 2 Vocales"),
            Text("The Asociados elect a Secretary and two Vocales. Candidates are announced before voting opens.",
                "Los Asociados eligen una Secretaría y dos Vocales. Las candidaturas se anuncian antes de abrir la votación.")),
        new("budget", AssemblyVoteKind.YesNo, RequiredMajority.Simple,
            Text("Approval of the budget", "Aprobación del presupuesto"),
            Text("The Board proposes the budget for the coming year. See the linked spreadsheet.",
                "La Junta propone el presupuesto del próximo año. Consulta la hoja enlazada.")),
        new("statutes", AssemblyVoteKind.YesNo, RequiredMajority.TwoThirds,
            Text("Amendment of the statutes", "Modificación de los estatutos"),
            Text("Amend article 12 so that assemblies may be held online. The full wording is in the linked pull request.",
                "Modificar el artículo 12 para que las asambleas puedan celebrarse en línea. El texto completo está en la propuesta enlazada.")),
    ];

    private static Dictionary<string, string> Text(string en, string es) =>
        new(StringComparer.OrdinalIgnoreCase) { ["en"] = en, ["es"] = es };

    private sealed record AgendaItemSpec(
        string Slug,
        AssemblyVoteKind Kind,
        RequiredMajority Majority,
        Dictionary<string, string> Title,
        Dictionary<string, string> Text);
}
