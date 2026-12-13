using AwesomeAssertions;
using Humans.Didit.Contracts;
using Humans.Didit.Services;
using NodaTime;

namespace Humans.Didit.Tests;

/// <summary>The stand-in for Didit on test hosts behaves like the real round trip.</summary>
public sealed class FakeDiditServiceTests
{
    private static readonly Guid Member = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static DiditSessionRequest Request() =>
        new(Member, "Ana", "García", new Uri("https://humans.test/YoungAdult/Result"), "en");

    [HumansFact]
    public async Task GetDecision_BeforeFinish_Pending()
    {
        var fake = new FakeDiditService();
        var session = await fake.StartAsync(Request());

        var decision = await fake.GetDecisionAsync(session.SessionId);

        decision.Should().Be(new DiditDecision(session.SessionId, Member, DiditStatus.Pending, null, false));
    }

    [HumansFact]
    public async Task Complete_Finished_ReturnsToCallerWithSessionId()
    {
        var fake = new FakeDiditService();
        var session = await fake.StartAsync(Request());

        var back = fake.Complete(session.SessionId, DiditStatus.Approved, new LocalDate(2003, 5, 17), nameMismatch: false);

        back.Should().Be(new Uri(
            $"https://humans.test/YoungAdult/Result?verificationSessionId={session.SessionId}&status=Approved"));
        (await fake.GetDecisionAsync(session.SessionId))!.BirthDate.Should().Be(new LocalDate(2003, 5, 17));
    }

    [HumansFact]
    public async Task GetDecision_UnknownSession_Null() =>
        (await new FakeDiditService().GetDecisionAsync("nope")).Should().BeNull();
}
