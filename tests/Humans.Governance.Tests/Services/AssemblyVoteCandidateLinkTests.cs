using AwesomeAssertions;
using Humans.Governance.Domain;
using Humans.Governance.Services;
using Humans.Governance.Services.Dtos;
using Humans.Governance.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Humans.Governance.Tests.Services;

/// <summary>A ranked option optionally linked to the member it is: saved, locked at open, exported and erased.</summary>
public sealed class AssemblyVoteCandidateLinkTests : IDisposable
{
    private readonly AssemblyVoteServiceFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [HumansFact]
    public async Task UpdateDraftAsync_LinkedCandidate_ReturnsLinkOnRead()
    {
        var vote = await _fx.AddVoteAsync(AssemblyVoteStatus.Draft, AssemblyVoteKind.RankedChoice);
        var member = Guid.NewGuid();

        var result = await _fx.Service.UpdateDraftAsync(vote.Id, Linked(vote, member), Guid.NewGuid(), Ct);

        result.Should().Be(AssemblyVoteActionResult.Ok);
        (await _fx.Service.GetDraftAsync(vote.Id, Ct))!.Options
            .ToDictionary(o => o.Key, o => o.UserId, StringComparer.Ordinal)
            .Should().BeEquivalentTo(new Dictionary<string, Guid?>(StringComparer.Ordinal) { ["ana"] = member, ["ben"] = null });
    }

    [HumansFact]
    public async Task UpdateDraftAsync_OpenVote_KeepsTheLink()
    {
        var vote = await _fx.AddVoteAsync(AssemblyVoteStatus.Open, AssemblyVoteKind.RankedChoice,
            options: [("ana", 0), ("ben", 1)]);
        var member = await LinkAsync(vote.Id, "ana");

        var result = await _fx.Service.UpdateDraftAsync(vote.Id, Linked(vote, Guid.NewGuid()), Guid.NewGuid(), Ct);

        result.Should().Be(AssemblyVoteActionResult.WrongState);
        (await OptionAsync(vote.Id, "ana")).UserId.Should().Be(member);
    }

    [HumansFact]
    public async Task ContributeForUserAsync_LinkedCandidate_ExportsTheCandidacy()
    {
        var vote = await _fx.AddVoteAsync(AssemblyVoteStatus.Closed, AssemblyVoteKind.RankedChoice,
            options: [("ana", 0), ("ben", 1)]);
        var member = await LinkAsync(vote.Id, "ana");

        var slices = await _fx.Service.ContributeForUserAsync(member, Ct);

        var json = System.Text.Json.JsonSerializer.Serialize(slices
            .Single(s => string.Equals(s.SectionName, AssemblyVoteService.AssemblyVoteCandidacies, StringComparison.Ordinal)).Data);
        json.Should().Contain("\"Vote\":\"Test vote\"").And.Contain("\"Label\":\"ana\"").And.NotContain("ben");
    }

    [HumansFact]
    public async Task EraseForUserAsync_LinkedCandidate_ClearsLinkKeepsLabel()
    {
        var vote = await _fx.AddVoteAsync(AssemblyVoteStatus.Closed, AssemblyVoteKind.RankedChoice,
            options: [("ana", 0), ("ben", 1)]);
        var member = await LinkAsync(vote.Id, "ana");

        await _fx.Service.EraseForUserAsync(member, Ct);

        var option = await OptionAsync(vote.Id, "ana");
        option.UserId.Should().BeNull();
        option.Label.Resolve("en", "en").Should().Be("ana");
    }

    [HumansFact]
    public async Task UpdateDraftAsync_BlankKeyLinkedCandidate_KeysByMemberId()
    {
        var vote = await _fx.AddVoteAsync(AssemblyVoteStatus.Draft, AssemblyVoteKind.RankedChoice);
        var member = Guid.NewGuid();

        await SaveAsync(vote, Candidate("", "Ana", member), Candidate("", "Ben"));

        (await KeysAsync(vote.Id)).Should().Equal(member.ToString("N"), "ben");
    }

    [HumansFact]
    public async Task UpdateDraftAsync_BlankKeyTypedName_KeysBySlug()
    {
        var vote = await _fx.AddVoteAsync(AssemblyVoteStatus.Draft, AssemblyVoteKind.RankedChoice);

        await SaveAsync(vote, Candidate("", " Ana  María-Ruiz! "), Candidate("", "Ben"));

        (await KeysAsync(vote.Id)).Should().Equal("ana-maría-ruiz", "ben");
    }

    [HumansFact]
    public async Task UpdateDraftAsync_BlankNameLinkedCandidate_UsesMemberName()
    {
        var vote = await _fx.AddVoteAsync(AssemblyVoteStatus.Draft, AssemblyVoteKind.RankedChoice);
        var member = Guid.NewGuid();
        _fx.StubActiveUsers(member);

        await SaveAsync(vote, Candidate("", "", member), Candidate("", "Ben"));

        (await _fx.Service.GetDraftAsync(vote.Id, Ct))!.Options[0].Label["en"].Should().Be("Member " + member);
    }

    [HumansFact]
    public async Task FindDraftProblemAsync_StandaloneRankedEmptyText_Refuses()
    {
        var vote = await _fx.AddVoteAsync(AssemblyVoteStatus.Draft, AssemblyVoteKind.RankedChoice);
        var draft = _fx.DraftFor(vote, AssemblyVoteKind.RankedChoice, ["ana", "ben"]) with
        {
            OfficialText = new Dictionary<string, string>(StringComparer.Ordinal)
        };

        (await _fx.Service.FindDraftProblemAsync(draft, Ct))
            .Should().Be("The text is empty in the official language (en).");
    }

    [HumansFact]
    public async Task FindDraftProblemAsync_BadCandidateLink_NamesTheLink()
    {
        var vote = await _fx.AddVoteAsync(AssemblyVoteStatus.Draft, AssemblyVoteKind.RankedChoice);
        var draft = _fx.DraftFor(vote, AssemblyVoteKind.RankedChoice, ["ana", "ben"]);

        (await _fx.Service.FindDraftProblemAsync(
                draft with { Options = [draft.Options[0] with { Url = "javascript:alert(1)" }, draft.Options[1]] }, Ct))
            .Should().Be("A candidate link must be a full web address starting with http:// or https://.");
    }

    [HumansFact]
    public async Task EraseForUserAsync_CandidateLink_ClearsIt()
    {
        var vote = await _fx.AddVoteAsync(AssemblyVoteStatus.Closed, AssemblyVoteKind.RankedChoice,
            options: [("ana", 0), ("ben", 1)]);
        var member = await LinkAsync(vote.Id, "ana", "https://example.org/ana");

        await _fx.Service.EraseForUserAsync(member, Ct);

        (await OptionAsync(vote.Id, "ana")).Url.Should().BeNull();
    }

    private static AssemblyVoteDraftOption Candidate(string key, string name, Guid? member = null) =>
        new(key, 0, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["en"] = name }, member);

    private async Task SaveAsync(AssemblyVote vote, params AssemblyVoteDraftOption[] candidates)
    {
        var draft = _fx.DraftFor(vote, AssemblyVoteKind.RankedChoice, []) with
        {
            Options = [.. candidates.Select((c, order) => c with { Order = order })]
        };
        (await _fx.Service.UpdateDraftAsync(vote.Id, draft, Guid.NewGuid(), Ct)).Should().Be(AssemblyVoteActionResult.Ok);
    }

    private async Task<List<string>> KeysAsync(Guid voteId) =>
        [.. (await _fx.Service.GetDraftAsync(voteId, Ct))!.Options.OrderBy(o => o.Order).Select(o => o.Key)];

    private AssemblyVoteDraft Linked(AssemblyVote vote, Guid member)
    {
        var draft = _fx.DraftFor(vote, AssemblyVoteKind.RankedChoice, ["ana", "ben"]);
        return draft with { Options = [draft.Options[0] with { UserId = member }, draft.Options[1]] };
    }

    private async Task<Guid> LinkAsync(Guid voteId, string key, string? url = null)
    {
        var member = Guid.NewGuid();
        var option = await _fx.Db.AssemblyVoteOptions.SingleAsync(o => o.VoteId == voteId && o.Key == key, Ct);
        option.UserId = member;
        option.Url = url;
        await _fx.Db.SaveChangesAsync(Ct);
        _fx.Db.ChangeTracker.Clear();
        return member;
    }

    private Task<AssemblyVoteOption> OptionAsync(Guid voteId, string key) =>
        _fx.Db.AssemblyVoteOptions.AsNoTracking().SingleAsync(o => o.VoteId == voteId && o.Key == key, Ct);
}
