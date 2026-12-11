using Humans.Base.Demo;
using Humans.Base.Interfaces;
using Humans.Didit.Contracts;
using Humans.Grants.Contracts;
using NodaTime;

namespace Humans.Under26.Services.Demo;

/// <summary>
/// One cast member passes a made-up Didit check and holds the under-26 grant; another has not checked, so the buy
/// page offers them the check. Needs an open Grants program with source key <c>under-26</c>; without one the report
/// says so and nothing is made.
/// </summary>
internal sealed class Under26DemoStory(
    Under26Service under26, IGrantWrite grants, IOrgTimeZone orgTimeZone, IClock clock) : IDemoStory
{
    private const string GrantKeyPrefix = "under26:grant:";
    private const int Holder = 1;
    private const int Asker = 2;

    public DemoStoryKey Key { get; } = new("under26");

    public IReadOnlyList<DemoStoryKey> After => [DemoCast.StoryKey];

    public async Task TellAsync(IDemoWorld world, CancellationToken ct)
    {
        if (!await under26.IsOnOfferAsync(ct))
        {
            world.Report("under26: no open Grants program with source key under-26 and an event, so nobody holds the " +
                "grant. Create one under Grants → Programs, then top up.");
            return;
        }

        var crowd = await world.MadeAsync(DemoCast.HumanKeyPrefix, ct);
        if (!crowd.TryGetValue(DemoCast.HumanKey(Holder), out var holder))
            return;

        await world.EnsureAsync(
            GrantKeyPrefix + DemoCast.HumanKey(Holder),
            async (_, token) => !await under26.OffersCheckAsync(holder, token),
            async (_, token) =>
            {
                var today = clock.GetCurrentInstant().InZone(orgTimeZone.Zone).Date;
                var decision = new DiditDecision($"demo-{holder:N}", holder, DiditStatus.Approved, today.PlusYears(-21), false);
                var outcome = await under26.DecideAsync(holder, decision, token);
                return outcome == Under26Outcome.Qualified
                    ? holder
                    : throw new InvalidOperationException($"Demo under-26 check came out {outcome}.");
            },
            ct);
        world.Report($"under26: {DemoCast.HumanKey(Holder)} holds the grant; {DemoCast.HumanKey(Asker)} is offered the check.");
    }

    public async Task RetireAsync(IDemoWorld world, CancellationToken ct)
    {
        foreach (var (key, holder) in await world.MadeAsync(GrantKeyPrefix, ct))
        {
            var revoked = await grants.RevokeAsync(Section.SourceKey, holder, "Demo reset", world.ActorUserId, ct);
            if (revoked.Succeeded)
                await world.MarkRetiredAsync(key, ct);
            else
                await world.MarkLeftBehindAsync(key, $"revoke refused: {revoked.Refusal}", ct);
        }
    }
}
