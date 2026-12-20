using Humans.Governance.Contracts;
using System.Text.Json;
using System.Text.Json.Serialization;
using Humans.Audit.Contracts;
using Humans.Auth.Contracts;
using Humans.Base.Constants;
using Humans.Email.Contracts;
using Humans.Gdpr.Contracts;
using Humans.Google.Contracts;
using Humans.Governance.Data;
using Humans.Governance.Domain;
using Humans.Governance.Services.Dtos;
using Humans.Notifications.Contracts;
using Humans.Teams.Contracts;
using Humans.Users.Contracts;
using NodaTime;
using NodaTime.Serialization.SystemTextJson;
using Humans.Base.Interfaces;
using Humans.Base.Extensions;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Humans.Governance.Services;

internal sealed class AssemblyVoteService(
    IAssemblyVoteRepository repository,
    IApplicationRepository applications,
    ISystemRoleService roleAssignments,
    ITeamService teams,
    IUserService users,
    IEmailService email,
    GovernanceEmails messages,
    INotificationEmitter notifications,
    INotificationAutoResolve notificationResolve,
    IAuditLogService audit,
    IGoogleTranslationService translation,
    IClock clock,
    IOrgTimeZone orgTimeZone,
    ILogger<AssemblyVoteService> logger)
    : IAssemblyVoteService, IUserDataContributor, IUserMerge
{
    /// <summary>The recurring job that closes lapsed votes and sends the T-24h reminder.</summary>
    internal const string LapseJobName = "governance-assembly-vote-lapse";

    /// <summary>
    /// Enums as names so a stored result survives CLR reordering; NodaTime because
    /// <see cref="AssemblyVoteResult.ComputedAt"/> would otherwise read back as <c>Instant.MinValue</c>.
    /// </summary>
    private static readonly JsonSerializerOptions ResultJsonOptions =
        new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } }
            .ConfigureForNodaTime(DateTimeZoneProviders.Tzdb);

    public async Task<AssemblyVoteResultsView?> GetResultsAsync(
        Guid voteId, CancellationToken ct = default)
    {
        var vote = await SettleAsync(voteId, ct);
        if (vote is null) return null;

        // The embargo: results exist only once the vote is closed, and Board and Admin get
        // no exemption here. The audited peek is the only early window.
        if (vote.Status != AssemblyVoteStatus.Closed || vote.ResultJson is null) return null;

        var result = JsonSerializer.Deserialize<AssemblyVoteResult>(vote.ResultJson, ResultJsonOptions);
        if (result is null)
        {
            logger.LogError("Stored result for assembly vote {VoteId} could not be read.", voteId);
            return null;
        }

        var elections = Elections(vote, result, await AgendaOfAsync(vote, result, ct));

        return new AssemblyVoteResultsView(
            // No viewer and no ballot: the vote is secret, and the page goes on a projector.
            await DetailAsync(vote, roster: null, ballot: null, ct),
            result,
            await PeekViewsAsync(voteId, ct),
            AssemblyVotePresentation.BuildActa(
                vote, result, await ClosedByNameAsync(vote, ct), orgTimeZone.Zone, elections?.Official),
            elections);
    }

    /// <summary>The settled votes an election's chain reads; none for a vote outside the chain.</summary>
    private async Task<IReadOnlyList<AssemblyVote>> AgendaOfAsync(
        AssemblyVote vote, AssemblyVoteResult result, CancellationToken ct) =>
        result.Method == AssemblyVoteMethod.RankedPairs && vote.GeneralAssemblyId is not null
            ? await SettleAllAsync(ct)
            : [];

    public async Task<IReadOnlyList<AssemblyVoteListItem>> GetAllForAdminAsync(
        CancellationToken ct = default)
    {
        var votes = await SettleAllAsync(ct);
        var items = new List<AssemblyVoteListItem>(votes.Count);

        // Every state, drafts included: this is the page Create redirects to, and its
        // Edit / Delete / Open controls are the only way a draft is ever progressed.
        foreach (var vote in votes)
        {
            items.Add(await BuildListItemAsync(vote, isOnRoster: false, hasBallot: false, ct));
        }

        return items;
    }

    public async Task<(AssemblyVoteResult? Result, AssemblyElections? Elections, bool Recorded)> PeekAsync(
        Guid voteId, Guid adminUserId, CancellationToken ct = default)
    {
        var vote = await SettleAsync(voteId, ct);
        if (vote is null) return (null, null, false);

        // The peek log records looking *early*, so only an open vote writes one, and Recorded =
        // false says so. The vote can lapse inside SettleAsync, so the caller cannot decide this.
        if (vote.Status != AssemblyVoteStatus.Open)
        {
            return await ReadStoredTallyAsync(vote, ct);
        }

        var now = clock.GetCurrentInstant();

        // The peek row and audit entry are written before the tally is handed back, so there is
        // no looking without a trace. A close in this gap makes it an ordinary results read.
        var recorded = await repository.AddPeekAsync(
            new AssemblyVotePeek
            {
                Id = Guid.NewGuid(),
                VoteId = vote.Id,
                AdminUserId = adminUserId,
                PeekedAt = now,
            }, ct);

        if (!recorded)
        {
            var closed = await repository.GetByIdAsync(vote.Id, ct);
            return closed is null
                ? (null, null, false)
                : await ReadStoredTallyAsync(closed, ct);
        }

        await audit.LogAsync(
            GovernanceAuditActions.AssemblyVotePeeked, GovernanceAuditSubjectTypes.AssemblyVote, vote.Id,
            $"Peeked at the live tally of open assembly vote {vote.Id}.", adminUserId);

        var live = await ComputeResultAsync(vote, ct);
        return (live, Elections(vote, live, await AgendaOfAsync(vote, live, ct)), true);
    }

    private async Task<(AssemblyVoteResult?, AssemblyElections?, bool)> ReadStoredTallyAsync(
        AssemblyVote vote, CancellationToken ct)
    {
        if (vote.ResultJson is not { } json) return (null, null, false);

        var result = JsonSerializer.Deserialize<AssemblyVoteResult>(json, ResultJsonOptions)!;
        return (result, Elections(vote, result, await AgendaOfAsync(vote, result, ct)), false);
    }

    public async Task<int> RunSweepAsync(CancellationToken ct = default)
    {
        var now = clock.GetCurrentInstant();

        // Reminders first: closing a lapsed vote makes its roster ineligible for one.
        var failures = new List<Exception>();
        var closed = 0;
        try
        {
            try
            {
                await SendRemindersAsync(now, failures, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                failures.Add(ex);
                logger.LogError(ex, "Assembly reminder discovery failed; continuing vote closure and recovery.");
            }

            var lapsed = await repository.GetLapsedOpenVotesAsync(now, ct);
            foreach (var vote in lapsed)
            {
                ct.ThrowIfCancellationRequested();
                // Counted only when the close landed: an admin's Stop or Cancel between the query
                // and the write owns the close, and the job must not report it as its own.
                if (await CloseAsync(vote, closedByUserId: null, ct))
                {
                    closed++;
                }
            }

            if (closed > 0)
            {
                logger.LogInformation("Closed {Count} lapsed assembly vote(s).", closed);
            }

            // A close interrupted after its status write leaves a vote that is Closed with no
            // result, which no lapse query finds — it is not Open any more. The read paths finish
            // one when somebody looks; this is so nobody has to. The whole table fits in memory.
            foreach (var vote in await repository.GetAllAsync(ct))
            {
                ct.ThrowIfCancellationRequested();
                await FinishInterruptedCloseAsync(vote, ct);
                try
                {
                    await RetryOpenedEmailsAsync(vote, failures, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    failures.Add(ex);
                    logger.LogError(ex, "Assembly vote {VoteId}: opening-email retry preparation failed.", vote.Id);
                }
            }
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            if (failures.Count > 0)
                throw new AggregateException("Assembly vote sweep failed before shutdown.", failures.Append(ex));
            logger.LogWarning("Assembly vote sweep interrupted by shutdown");
            throw;
        }
        catch (Exception ex) when (failures.Count > 0)
        {
            throw new AggregateException("Assembly vote sweep failed after earlier delivery failures.", failures.Append(ex));
        }
        if (failures.Count > 0)
            throw new AggregateException("Failed to complete one or more assembly vote email deliveries.", failures);
        return closed;
    }

    /// <summary>
    /// Art. 17 erasure is partial here, and deliberately so: a vote is the association's
    /// record of a decision it took, so the ballot survives while the person is unlinked
    /// from it.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string?> Erasure =
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [AssemblyVotes] =
                "Partially retained: the member's roster row is anonymized (the link to the "
                + "account is removed) but the row and its ballot are kept, because the vote "
                + "is the association's legal record of an agreement it adopted and the "
                + "turnout and stored result must stay arithmetically valid "
                + "(Ley Organica 1/2002 Art. 14; GDPR Art. 17(3)(b) and (e)). After erasure "
                + "the ballot can no longer be attributed to the person.",

            [AssemblyVoteCandidacies] =
                "Partially retained: the link from a candidate to the member's account and the "
                + "candidate's own web link are removed, but the candidate's label stays, because "
                + "who stood in an election is part of the association's record of it "
                + "(GDPR Art. 17(3)(b) and (e)).",

            [AssemblyVoteActions] =
                "Retained: who drafted, opened or closed a vote, and who looked at a live "
                + "tally before it closed, are part of the association's record of how the "
                + "decision was taken — the acta names the closer and the results page "
                + "publishes the early-view list (GDPR Art. 17(3)(b) and (e)).",
        };

    public IReadOnlyDictionary<string, string?> ErasureDeclaration => Erasure;

    public async Task EraseForUserAsync(Guid userId, CancellationToken ct)
    {
        var anonymized = await repository.AnonymizeRosterForUserAsync(userId, ct);
        if (anonymized > 0)
        {
            logger.LogInformation(
                "Anonymized {Count} assembly-vote roster row(s) for the erased user.", anonymized);
        }

        var unlinked = await repository.UnlinkCandidaciesAsync(userId, ct);
        if (unlinked > 0)
        {
            logger.LogInformation(
                "Unlinked {Count} assembly-vote candidacy(ies) from the erased user.", unlinked);
        }
    }

    /// <summary>
    /// Folds a merged account into the surviving one — the section's own actor columns only.
    /// Roster rows and ballots stay exactly as they were cast: they record what happened at
    /// the vote, not who holds the account today, and a human enrolled or voting twice is a
    /// defect in the vote that the merge must not erase. Each such row is audited so the
    /// Board can see the merge found it and left it standing.
    /// </summary>
    public async Task ReassignAsync(
        Guid mergedFromUserId, Guid mergedToUserId, Guid actorUserId, Instant now, CancellationToken ct)
    {
        var rosteredVoteIds =
            await repository.ReassignVoteActorsToUserAsync(mergedFromUserId, mergedToUserId, ct);

        foreach (var voteId in rosteredVoteIds)
        {
            await audit.LogAsync(
                GovernanceAuditActions.AssemblyVoteRosterMerged, GovernanceAuditSubjectTypes.AssemblyVote, voteId,
                $"Account merge: the merged-away account {mergedFromUserId} was on this "
                + "vote's roster, and its roster row and any ballot were left as cast. The "
                + "roster and the ballot record what happened at the vote, so if both "
                + "accounts voted, that double vote stays visible rather than being tidied "
                + "away. The merge chain resolves the surviving account to the merged-away "
                + "id.",
                actorUserId, voteId, GovernanceAuditSubjectTypes.AssemblyVote);
        }
    }

    private const int MaxCancelReasonLength = 4000; // governance_assembly_votes.CancelReason

    public async Task<(AssemblyVoteActionResult Result, string? EarlierItem)> OpenAsync(
        Guid voteId, Guid adminUserId, CancellationToken ct = default)
    {
        var vote = await repository.GetByIdAsync(voteId, ct);
        if (vote is null) return (AssemblyVoteActionResult.NotFound, null);
        if (vote.Status != AssemblyVoteStatus.Draft) return (AssemblyVoteActionResult.WrongState, null);

        var now = clock.GetCurrentInstant();
        if (vote.ClosesAt <= now) return (AssemblyVoteActionResult.Invalid, null);

        // A ranked draft may be saved empty while its candidates are unknown; a ballot needs one.
        if (vote.Kind == AssemblyVoteKind.RankedChoice && vote.Options.Count == 0)
            return (AssemblyVoteActionResult.Invalid, null);

        var all = await repository.GetAllAsync(ct);
        var (place, earlier) = ChainPlace(vote, all, opening: true);
        if (place != AssemblyVoteActionResult.Ok)
            return (place, earlier?.Title.Resolve(earlier.OfficialCulture, earlier.OfficialCulture));

        var links = CandidateLinks(vote, all);
        if (links != AssemblyVoteActionResult.Ok) return (links, null);

        var roster = await BuildRosterAsync(vote, ct);
        if (roster.Count == 0) return (AssemblyVoteActionResult.Invalid, null);

        // Building the roster reads three other sections, so the announced deadline can pass
        // while it runs. A vote that opens already lapsed is open for no time at all: the next
        // sweep closes it, having given its electorate no chance to vote.
        now = clock.GetCurrentInstant();
        if (vote.ClosesAt <= now) return (AssemblyVoteActionResult.Invalid, null);

        vote.Status = AssemblyVoteStatus.Open;
        vote.OpenedAt = now;
        vote.OpenedByUserId = adminUserId;
        // UpdatedAt is deliberately left as read: the repository compares it against the
        // persisted row to tell a draft edit that landed while this roster was being built
        // from this open, and stamps it once the open is accepted.

        // Refused means somebody else opened this vote while its roster was being built.
        // Theirs is the roster that counts, and nothing below should run a second time.
        if (!await repository.OpenWithRosterAsync(vote, roster, ct))
            return (AssemblyVoteActionResult.WrongState, null);

        var officialCount = roster.Count(r => r.IsOfficial);
        await AfterTransitionAsync(
            "auditing the vote opening", vote.Id,
            _ => audit.LogAsync(
                GovernanceAuditActions.AssemblyVoteOpened, GovernanceAuditSubjectTypes.AssemblyVote, vote.Id,
                $"Opened assembly vote {vote.Id}: {officialCount} official and "
                + $"{roster.Count - officialCount} indicative roster members.",
                adminUserId));

        await AfterTransitionAsync(
            "notifying the roster that the vote opened", vote.Id,
            token => NotifyRosterOpenedAsync(vote, roster, token));
        return (AssemblyVoteActionResult.Ok, null);
    }

    public async Task<AssemblyVoteActionResult> StopAsync(
        Guid voteId, Guid adminUserId, CancellationToken ct = default)
    {
        // Settle first: past ClosesAt the vote is already closed, and stopping it then would
        // attribute a lapse to the admin who happened to click.
        var vote = await SettleAsync(voteId, ct);
        if (vote is null) return AssemblyVoteActionResult.NotFound;
        if (vote.Status != AssemblyVoteStatus.Open) return AssemblyVoteActionResult.WrongState;

        // Refused means the vote reached a terminal state first — its own lapse, or another
        // admin's stop. The vote is closed either way, but not by this request.
        if (!await CloseAsync(vote, adminUserId, ct))
        {
            return AssemblyVoteActionResult.WrongState;
        }

        return AssemblyVoteActionResult.Ok;
    }

    public async Task<AssemblyVoteActionResult> ChangeSeatsAsync(
        Guid voteId, int seats, Guid adminUserId, CancellationToken ct = default)
    {
        if (seats < 1) return AssemblyVoteActionResult.Invalid;

        var vote = await SettleAsync(voteId, ct);
        if (vote is null) return AssemblyVoteActionResult.NotFound;
        // Closed is excluded: its stored result was counted for the old number.
        if (vote.Status != AssemblyVoteStatus.Open || vote.Kind != AssemblyVoteKind.RankedChoice)
            return AssemblyVoteActionResult.WrongState;

        var previous = vote.Seats ?? 1;
        var readAt = vote.UpdatedAt;
        vote.Seats = seats;
        vote.UpdatedAt = clock.GetCurrentInstant();
        if (!await repository.UpdateAsync(vote, AssemblyVoteStatus.Open, readAt, ct))
            return AssemblyVoteActionResult.WrongState;

        await AfterTransitionAsync(
            "auditing the seat change", vote.Id,
            _ => audit.LogAsync(
                GovernanceAuditActions.AssemblyVoteSeatsChanged, GovernanceAuditSubjectTypes.AssemblyVote, vote.Id,
                string.Create(CultureInfo.InvariantCulture, $"Changed seats of open assembly vote {vote.Id} from {previous} to {seats}."),
                adminUserId));

        return AssemblyVoteActionResult.Ok;
    }

    public async Task<AssemblyVoteActionResult> CancelAsync(
        Guid voteId, string reason, Guid adminUserId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason)) return AssemblyVoteActionResult.Invalid;
        // Its own column is varchar(4000); over that the update dies on the insert, which is
        // a 500 where "that cancellation was rejected" is the honest answer.
        if (!Fits(reason, MaxCancelReasonLength)) return AssemblyVoteActionResult.Invalid;

        // Settle first: a vote whose deadline has passed is Closed with its result stored,
        // and cancelling it then would erase that result and the decision it recorded.
        var vote = await SettleAsync(voteId, ct);
        if (vote is null) return AssemblyVoteActionResult.NotFound;
        if (vote.Status != AssemblyVoteStatus.Open) return AssemblyVoteActionResult.WrongState;

        var now = clock.GetCurrentInstant();
        vote.Status = AssemblyVoteStatus.Cancelled;
        vote.ClosedAt = now;
        vote.ClosedByUserId = adminUserId;
        vote.CancelReason = reason;
        vote.UpdatedAt = now;

        // No result is computed: a cancelled vote decided nothing, and the ballots stay only
        // as a record that it was attempted. A refused write means the vote closed first,
        // and a closed vote is never cancelled out of its result.
        if (!await repository.UpdateAsync(vote, AssemblyVoteStatus.Open, ct: ct))
            return AssemblyVoteActionResult.WrongState;

        await ClearOpenNotificationAsync(vote, adminUserId, ct);

        await AfterTransitionAsync(
            "auditing the vote cancellation", vote.Id,
            _ => audit.LogAsync(
                GovernanceAuditActions.AssemblyVoteCancelled, GovernanceAuditSubjectTypes.AssemblyVote, vote.Id,
                $"Cancelled assembly vote {vote.Id}: {reason}",
                adminUserId));

        await AfterTransitionAsync(
            "notifying the roster that the vote was cancelled", vote.Id,
            token => NotifyRosterCancelledAsync(vote, token));
        return AssemblyVoteActionResult.Ok;
    }

    internal const string AssemblyVotes = "AssemblyVotes";
    internal const string AssemblyVoteActions = "AssemblyVoteActions";
    internal const string AssemblyVoteCandidacies = "AssemblyVoteCandidacies";

    public async Task<IReadOnlyList<UserDataSlice>> ContributeForUserAsync(
        Guid userId, CancellationToken ct)
    {
        var info = await users.GetUserInfoAsync(userId, ct);

        // Plus every account merged into this one: the merge leaves roster rows and ballots on
        // the merged-away id, and the erasure path follows the same chain.
        IReadOnlyList<(AssemblyVoteRoster Roster, AssemblyVote Vote, AssemblyBallot? Ballot)> record = [];
        foreach (var id in info?.AllUserIds ?? [userId])
        {
            record = [.. record, .. await repository.GetVotingRecordForUserAsync(id, ct)];
        }

        var rows = record
            .Select(x => new
            {
                Vote = x.Vote.Title.Resolve(x.Vote.OfficialCulture, x.Vote.OfficialCulture),
                x.Vote.Status,
                ClosesAt = x.Vote.ClosesAt.ToIso8601(),
                Entitlement = x.Roster.IsOfficial ? "Official" : "Indicative",
                x.Roster.Tier,
                x.Roster.IsBoardMember,
                Ballot = x.Ballot is null
                    ? null
                    : new
                    {
                        x.Ballot.Choice,
                        x.Ballot.Ranking,
                        x.Ballot.Revision,
                        CastAt = x.Ballot.CastAt.ToIso8601(),
                        UpdatedAt = x.Ballot.UpdatedAt.ToIso8601(),
                        History = x.Ballot.History
                            .OrderBy(h => h.Revision)
                            .Select(h => new
                            {
                                h.Revision,
                                h.Choice,
                                h.Ranking,
                                RecordedAt = h.RecordedAt.ToIso8601(),
                            })
                            .ToList(),
                    },
            })
            .ToList();

        // The survivor's id alone, not AllUserIds — the mirror image of the roster read above.
        // ReassignAsync moves the actor columns onto the survivor at merge time, so a merged-away
        // id owns no actor rows and asking with the raw id returns an empty slice.
        var actorId = info?.Id ?? userId;
        var (acted, peeks) = await repository.GetActorRecordForUserAsync(actorId, ct);

        var actions = acted
            .Select(v => new
            {
                Vote = v.Title.Resolve(v.OfficialCulture, v.OfficialCulture),
                v.Status,
                Roles = new[]
                    {
                        v.CreatedByUserId == actorId ? "Drafted" : null,
                        v.OpenedByUserId == actorId ? "Opened" : null,
                        v.ClosedByUserId == actorId ? "Closed" : null,
                    }
                    .OfType<string>()
                    .ToList(),
                CreatedAt = v.CreatedAt.ToIso8601(),
                OpenedAt = v.OpenedAt.ToIso8601(),
                ClosedAt = v.ClosedAt.ToIso8601(),
            })
            .ToList();

        var peekRows = peeks
            .Select(x => new
            {
                Vote = x.Vote.Title.Resolve(x.Vote.OfficialCulture, x.Vote.OfficialCulture),
                PeekedAt = x.Peek.PeekedAt.ToIso8601(),
            })
            .ToList();

        // Every id in the chain: a link set before a merge still names the merged-away id.
        var chain = (info?.AllUserIds ?? [userId]).ToHashSet();
        var candidacies = (await repository.GetAllAsync(ct))
            .SelectMany(v => v.Options
                .Where(o => o.UserId is { } id && chain.Contains(id))
                .Select(o => new
                {
                    Vote = v.Title.Resolve(v.OfficialCulture, v.OfficialCulture),
                    Label = o.Label.Resolve(v.OfficialCulture, v.OfficialCulture),
                    Link = o.Url,
                    v.Status,
                }))
            .ToList();

        return
        [
            new UserDataSlice(AssemblyVotes, rows),
            new UserDataSlice(AssemblyVoteActions,
                new { RanVotes = actions, Peeks = peekRows }),
            new UserDataSlice(AssemblyVoteCandidacies, candidacies),
        ];
    }

    // Bounded text columns, mirrored from the EF configurations: form text is checked with Fits
    // so an over-long value is a rejected draft rather than a 500. Title's jsonb column is
    // uncapped, but it is copied into bounded email and notification columns after an
    // irreversible transition, so it is bounded at the draft while the vote is still editable.
    internal const int MaxTitleLength = 200;
    internal const int MaxOptionKeyLength = 100;
    internal const int MaxInfoUrlLength = 2000;
    internal const int MaxCultureLength = 10;

    private static bool Fits(string? value, int max) => (value?.Length ?? 0) <= max;

    public async Task<AssemblyVoteDraft?> GetDraftAsync(Guid voteId, CancellationToken ct = default)
    {
        var vote = await repository.GetByIdAsync(voteId, ct);
        if (vote is null) return null;

        return new AssemblyVoteDraft(
            vote.Title.Values.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
            vote.OfficialText.Values.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
            vote.OfficialCulture,
            vote.InfoUrl,
            vote.Kind,
            vote.RequiredMajority,
            vote.IndicativeAudience,
            vote.BallotDisclosure,
            vote.AssemblyDate,
            vote.ClosesAt,
            [.. vote.Options
                .Select(o => new AssemblyVoteDraftOption(
                    o.Key, o.Order, o.Label.Values.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase),
                    o.UserId, o.Url))],
            vote.GeneralAssemblyId,
            vote.AgendaOrder,
            vote.Seats);
    }

    public async Task<(Guid? VoteId, AssemblyVoteActionResult Result)> CreateDraftAsync(
        AssemblyVoteDraft draft, Guid actorUserId, CancellationToken ct = default)
    {
        var (assemblyFound, resolved) = await ResolveAssemblyAsync(await CompleteCandidatesAsync(draft, ct), ct);
        if (!assemblyFound || !IsDraftValid(resolved)) return (null, AssemblyVoteActionResult.Invalid);
        if (await VotingOpenedAsync(resolved.GeneralAssemblyId, ct)) return (null, AssemblyVoteActionResult.WrongState);

        var now = clock.GetCurrentInstant();
        var vote = new AssemblyVote
        {
            Id = Guid.NewGuid(),
            CreatedByUserId = actorUserId,
            CreatedAt = now,
        };

        ApplyDraft(vote, resolved, now);
        var (place, _) = ChainPlace(vote, await repository.GetAllAsync(ct), opening: false);
        if (place != AssemblyVoteActionResult.Ok) return (null, place);

        foreach (var option in OptionsFor(vote.Id, resolved))
        {
            vote.Options.Add(option);
        }

        await repository.AddAsync(vote, ct);

        await audit.LogAsync(
            GovernanceAuditActions.AssemblyVoteDrafted, GovernanceAuditSubjectTypes.AssemblyVote, vote.Id,
            $"Drafted assembly vote {vote.Id}: {vote.Title.Resolve(vote.OfficialCulture, vote.OfficialCulture)}",
            actorUserId);
        return (vote.Id, AssemblyVoteActionResult.Ok);
    }

    public async Task<AssemblyVoteActionResult> UpdateDraftAsync(
        Guid voteId, AssemblyVoteDraft draft, Guid actorUserId, CancellationToken ct = default)
    {
        var vote = await repository.GetByIdAsync(voteId, ct);
        if (vote is null) return AssemblyVoteActionResult.NotFound;

        // Content is immutable once the electorate has been told what it is voting on.
        if (vote.Status != AssemblyVoteStatus.Draft) return AssemblyVoteActionResult.WrongState;
        var (assemblyFound, resolved) = await ResolveAssemblyAsync(await CompleteCandidatesAsync(draft, ct), ct);
        if (!assemblyFound || !IsDraftValid(resolved)) return AssemblyVoteActionResult.Invalid;
        if (resolved.GeneralAssemblyId != vote.GeneralAssemblyId && await VotingOpenedAsync(resolved.GeneralAssemblyId, ct))
            return AssemblyVoteActionResult.WrongState;

        ApplyDraft(vote, resolved, clock.GetCurrentInstant());
        var (place, _) = ChainPlace(vote, await repository.GetAllAsync(ct), opening: false);
        if (place != AssemblyVoteActionResult.Ok) return place;

        // Refused means the vote opened between the read above and this write, and content is
        // immutable from that moment — the same answer the status check above would have given.
        if (!await repository.ReplaceOptionsAsync(vote, OptionsFor(vote.Id, resolved), ct))
            return AssemblyVoteActionResult.WrongState;

        await audit.LogAsync(
            GovernanceAuditActions.AssemblyVoteDraftEdited, GovernanceAuditSubjectTypes.AssemblyVote, vote.Id,
            $"Edited draft assembly vote {vote.Id}: {vote.Title.Resolve(vote.OfficialCulture, vote.OfficialCulture)}",
            actorUserId);
        return AssemblyVoteActionResult.Ok;
    }

    public async Task<int> PreFillTranslationsAsync(
        Guid voteId, IReadOnlyList<string> targetCultures, Guid actorUserId,
        CancellationToken ct = default)
    {
        var vote = await repository.GetByIdAsync(voteId, ct);
        if (vote is null) return 0;
        // Draft-only, same reason content is: translating a motion the electorate is already
        // voting on would change what some members read mid-vote.
        if (vote.Status != AssemblyVoteStatus.Draft) return 0;

        // The revision being translated. Google's round-trip is long enough for the Board to
        // edit the draft in between, and this write carries every authored field.
        var readAt = vote.UpdatedAt;

        var source = vote.OfficialCulture;

        // Every authored text as a mutable bag, so one batched call per culture fills them all.
        var title = Copy(vote.Title);
        var officialText = Copy(vote.OfficialText);
        var options = vote.Options.Select(o => new { Option = o, Label = Copy(o.Label) }).ToList();

        List<Dictionary<string, string>> all = [title, officialText, .. options.Select(o => o.Label)];

        var filled = 0;
        foreach (var target in targetCultures.Where(
                     t => !string.Equals(t, source, StringComparison.OrdinalIgnoreCase)))
        {
            // Blanks only. Authored text is never overwritten — the Board's own wording in any
            // culture outranks a machine's, and the official culture stays the binding version.
            var pending = all.Where(d => HasText(d, source) && !HasText(d, target)).ToList();
            if (pending.Count == 0) continue;

            var translated = await translation.TranslateAsync(
                [.. pending.Select(d => d[source])], source, target, ct);
            for (var i = 0; i < pending.Count; i++)
            {
                pending[i][target] = translated[i];
            }

            filled += pending.Count;
        }

        if (filled == 0) return 0;

        vote.Title = new GovernanceLocalizedText(title);
        vote.OfficialText = new GovernanceLocalizedText(officialText);
        foreach (var o in options)
        {
            o.Option.Label = new GovernanceLocalizedText(o.Label);
        }

        vote.UpdatedAt = clock.GetCurrentInstant();

        // Refused means the draft moved on while the translations were being fetched — it
        // opened, or somebody edited it. Nothing was stored, so nothing was filled.
        if (!await repository.UpdateAsync(vote, AssemblyVoteStatus.Draft, readAt, ct)) return 0;

        // Not audited: it only fills blanks the Board reviews, and the Board's next save is.
        logger.LogInformation(
            "Assembly vote {VoteId}: pre-filled {Count} missing translations from {Source} for {ActorUserId}",
            vote.Id, filled, source, actorUserId);

        return filled;

        static Dictionary<string, string> Copy(GovernanceLocalizedText text) =>
            new(text.Values, StringComparer.OrdinalIgnoreCase);

        static bool HasText(Dictionary<string, string> values, string culture) =>
            values.TryGetValue(culture, out var v) && !string.IsNullOrWhiteSpace(v);
    }

    public async Task<AssemblyVoteActionResult> DeleteDraftAsync(
        Guid voteId, Guid actorUserId, CancellationToken ct = default)
    {
        var vote = await repository.GetByIdAsync(voteId, ct);
        if (vote is null) return AssemblyVoteActionResult.NotFound;
        if (vote.Status != AssemblyVoteStatus.Draft) return AssemblyVoteActionResult.WrongState;

        // Refused means the vote opened between the read above and this delete, and an open
        // vote is never deleted — the same answer the status check above would have given.
        if (!await repository.DeleteAsync(voteId, ct)) return AssemblyVoteActionResult.WrongState;

        await audit.LogAsync(
            GovernanceAuditActions.AssemblyVoteDraftDeleted, GovernanceAuditSubjectTypes.AssemblyVote, voteId,
            $"Deleted draft assembly vote {voteId}: {vote.Title.Resolve(vote.OfficialCulture, vote.OfficialCulture)}",
            actorUserId);
        return AssemblyVoteActionResult.Ok;
    }

    /// <summary>
    /// A draft is saveable when it has a title in its official culture, binding text there unless
    /// it is ranked (an election's ballot is its candidates), a future closing time, and — for a ranked vote — either no options yet (an election whose
    /// candidates are announced later; Open refuses it) or at least two distinctly-keyed options,
    /// each labelled in the official culture. The label is what a voter reads on the ballot;
    /// a keyed-but-unlabelled option would open as a blank line on a binding vote.
    /// </summary>
    public async Task<string?> FindDraftProblemAsync(AssemblyVoteDraft draft, CancellationToken ct = default)
    {
        var (assemblyFound, resolved) = await ResolveAssemblyAsync(await CompleteCandidatesAsync(draft, ct), ct);
        return assemblyFound ? DraftProblem(resolved) : "That General Assembly no longer exists.";
    }

    private bool IsDraftValid(AssemblyVoteDraft draft) => DraftProblem(draft) is null;

    /// <summary>The one reason a draft is refused, in words for the form; null when it is valid.</summary>
    private string? DraftProblem(AssemblyVoteDraft draft)
    {
        // An out-of-range numeric enum binds silently and falls through to the wrong default — an
        // undefined Kind opens with no options yet counts as ranked. Content locks at open.
        if (!Enum.IsDefined(draft.Kind)) return "The vote kind is not one of the choices.";
        if (!Enum.IsDefined(draft.RequiredMajority)) return "The required majority is not one of the choices.";
        if (!Enum.IsDefined(draft.IndicativeAudience)) return "The indicative audience is not one of the choices.";
        if (!Enum.IsDefined(draft.BallotDisclosure)) return "The ballot disclosure is not one of the choices.";
        if (string.IsNullOrWhiteSpace(draft.OfficialCulture)) return "Choose the official language.";
        if (!Fits(draft.OfficialCulture, MaxCultureLength)) return "The official language code is too long.";
        if (!Fits(draft.InfoUrl, MaxInfoUrlLength)) return $"The link is longer than {MaxInfoUrlLength} characters.";
        if (!string.IsNullOrWhiteSpace(draft.InfoUrl) && SafeInfoUrl(draft.InfoUrl) is null)
            return "The link must be a full web address starting with http:// or https://.";
        if (!draft.Title.TryGetValue(draft.OfficialCulture, out var title)
            || string.IsNullOrWhiteSpace(title))
            return $"The title is empty in the official language ({draft.OfficialCulture}).";
        if (draft.Title.Values.Any(t => !Fits(t, MaxTitleLength)))
            return $"A title is longer than {MaxTitleLength} characters.";
        // An election on an agenda is its role and its candidates; anything else states what is voted on.
        var isElection = draft.Kind == AssemblyVoteKind.RankedChoice && draft.GeneralAssemblyId is not null;
        if (!isElection
            && (!draft.OfficialText.TryGetValue(draft.OfficialCulture, out var text) || string.IsNullOrWhiteSpace(text)))
            return $"The text is empty in the official language ({draft.OfficialCulture}).";
        if (draft.ClosesAt <= clock.GetCurrentInstant())
        {
            return draft.GeneralAssemblyId is null
                ? "The closing time is in the past."
                : $"This assembly started more than {AgendaItemBackstop.Days} days ago, so its agenda can no longer change.";
        }

        if (draft.Kind != AssemblyVoteKind.RankedChoice) return null;

        // A 2/3 threshold has no defined meaning in a ranked count, and the acta would claim a
        // threshold the count never applied. Qualified majorities are asked as YesNo questions.
        if (draft.RequiredMajority != RequiredMajority.Simple)
            return "A ranked vote can only use a simple majority.";
        if (draft.Seats is < 1) return "Seats must be 1 or more.";
        if (draft.Options.Count == 0) return null;

        if (draft.Options.Any(o => !HasName(o, draft.OfficialCulture)))
            return $"A candidate has no name in the official language ({draft.OfficialCulture}).";
        if (draft.Options.Any(o => string.IsNullOrWhiteSpace(o.Key))) return "A candidate has no key.";
        if (draft.Options.Any(o => !Fits(o.Key, MaxOptionKeyLength)))
            return $"A candidate key is longer than {MaxOptionKeyLength} characters.";
        if (draft.Options.Any(o => !Fits(o.Url, MaxInfoUrlLength)))
            return $"A candidate link is longer than {MaxInfoUrlLength} characters.";
        if (draft.Options.Any(o => !string.IsNullOrWhiteSpace(o.Url) && SafeInfoUrl(o.Url) is null))
            return "A candidate link must be a full web address starting with http:// or https://.";
        return draft.Options.Select(o => o.Key).Distinct(StringComparer.Ordinal).Count() == draft.Options.Count
            ? null
            : "Two candidates have the same key.";
    }

    private static bool HasName(AssemblyVoteDraftOption option, string culture) =>
        option.Label.TryGetValue(culture, out var label) && !string.IsNullOrWhiteSpace(label);

    /// <summary>
    /// Fills what the election form leaves blank: a linked member's name in the official culture,
    /// and the key. The count reads "same key = same person" across an assembly's elections, so a
    /// member's key is their id, the same in every election they stand in; an unlinked name's is a
    /// slug of it. A key already given is kept.
    /// </summary>
    private async Task<AssemblyVoteDraft> CompleteCandidatesAsync(AssemblyVoteDraft draft, CancellationToken ct)
    {
        if (draft.Kind != AssemblyVoteKind.RankedChoice) return draft;

        var unnamed = draft.Options
            .Where(o => o.UserId is not null && !HasName(o, draft.OfficialCulture))
            .Select(o => o.UserId!.Value)
            .Distinct()
            .ToList();
        var infos = unnamed.Count == 0 ? null : await users.GetUserInfosAsync(unnamed, ct);

        return draft with
        {
            Options = [.. draft.Options.Select(o =>
            {
                var label = o.UserId is { } id && infos is not null && infos.TryGetValue(id, out var info)
                    ? new Dictionary<string, string>(o.Label, StringComparer.OrdinalIgnoreCase) { [draft.OfficialCulture] = info.BurnerName }
                    : o.Label;
                var key = !string.IsNullOrWhiteSpace(o.Key) ? o.Key
                    : o.UserId is { } member ? member.ToString("N")
                    : Slug(label.GetValueOrDefault(draft.OfficialCulture));
                return o with { Key = key, Label = label };
            })],
        };
    }

    /// <summary>Lowercase letters and digits, any other run as one dash, cut to a key's length.</summary>
    private static string Slug(string? name)
    {
        var slug = new StringBuilder();
        foreach (var c in (name ?? string.Empty).ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c)) slug.Append(c);
            else if (slug.Length > 0 && slug[^1] != '-') slug.Append('-');
        }

        var text = slug.ToString();
        return text[..Math.Min(text.Length, MaxOptionKeyLength)].Trim('-');
    }

    // Used on reads too: older rows may predate URL validation.
    internal static string? SafeInfoUrl(string? url)
    {
        var trimmed = url?.Trim();
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https" ? trimmed : null;
    }

    private static void ApplyDraft(AssemblyVote vote, AssemblyVoteDraft draft, Instant now)
    {
        vote.Title = new GovernanceLocalizedText(draft.Title.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase));
        vote.OfficialText = new GovernanceLocalizedText(
            draft.OfficialText.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase));
        vote.OfficialCulture = draft.OfficialCulture;
        vote.InfoUrl = SafeInfoUrl(draft.InfoUrl);
        vote.Kind = draft.Kind;
        vote.RequiredMajority = draft.RequiredMajority;
        vote.IndicativeAudience = draft.IndicativeAudience;
        vote.BallotDisclosure = draft.BallotDisclosure;
        vote.AssemblyDate = draft.AssemblyDate;
        vote.GeneralAssemblyId = draft.GeneralAssemblyId;
        vote.AgendaOrder = draft.AgendaOrder;
        vote.Seats = draft.Kind == AssemblyVoteKind.RankedChoice ? draft.Seats : null;
        vote.ClosesAt = draft.ClosesAt;
        vote.UpdatedAt = now;
    }

    /// <summary>
    /// Whether a ranked agenda item may take its place in its assembly's chain. Who an election
    /// elects is worked out from the ranked items before it, so a ranked item may never come before
    /// one that has opened or closed: that result is published and must not change. Opening also
    /// needs an agenda order of its own, so the chain never falls back on creation time, and waits
    /// for every earlier ranked draft, so no draft is stranded behind an item it would come before.
    /// <c>Earlier</c> names that draft.
    /// </summary>
    private static (AssemblyVoteActionResult Result, AssemblyVote? Earlier) ChainPlace(
        AssemblyVote vote, IReadOnlyList<AssemblyVote> all, bool opening)
    {
        if (vote.Kind != AssemblyVoteKind.RankedChoice || vote.GeneralAssemblyId is not { } assemblyId)
            return (AssemblyVoteActionResult.Ok, null);

        var others = all
            .Where(v => v.Id != vote.Id && v.GeneralAssemblyId == assemblyId
                        && v.Kind == AssemblyVoteKind.RankedChoice && v.Status != AssemblyVoteStatus.Cancelled)
            .ToList();

        if (others.Any(v => v.Status != AssemblyVoteStatus.Draft && AgendaPosition(vote).CompareTo(AgendaPosition(v)) < 0))
            return (AssemblyVoteActionResult.ChainLocked, null);

        if (!opening) return (AssemblyVoteActionResult.Ok, null);

        if (vote.AgendaOrder is null || others.Any(v => v.AgendaOrder == vote.AgendaOrder))
            return (AssemblyVoteActionResult.ChainOrderUnclear, null);

        var earlier = others
            .Where(v => v.Status == AssemblyVoteStatus.Draft && AgendaPosition(v).CompareTo(AgendaPosition(vote)) < 0)
            .MinBy(AgendaPosition);
        return earlier is null ? (AssemblyVoteActionResult.Ok, null) : (AssemblyVoteActionResult.ChainWaiting, earlier);
    }

    /// <summary>
    /// The count reads "same key = same person" across an assembly's ranked items, and a linked
    /// member is shown as that person: each linked member stands under one key, and each key names
    /// one member. A key linked in one item and left unlinked in another is allowed.
    /// </summary>
    private static AssemblyVoteActionResult CandidateLinks(AssemblyVote vote, IReadOnlyList<AssemblyVote> all)
    {
        IEnumerable<AssemblyVote> items = vote.Kind == AssemblyVoteKind.RankedChoice
                                          && vote.GeneralAssemblyId is { } assemblyId
            ? all.Where(v => v.Id != vote.Id && v.GeneralAssemblyId == assemblyId
                             && v.Kind == AssemblyVoteKind.RankedChoice && v.Status != AssemblyVoteStatus.Cancelled)
                .Append(vote)
            : [vote];

        var links = items
            .SelectMany(v => v.Options)
            .Where(o => o.UserId is not null)
            .Select(o => (o.Key, UserId: o.UserId!.Value))
            .Distinct()
            .ToList();

        if (links.GroupBy(l => l.UserId).Any(g => g.Count() > 1))
            return AssemblyVoteActionResult.CandidateUnderTwoKeys;
        if (links.GroupBy(l => l.Key, StringComparer.Ordinal).Any(g => g.Count() > 1))
            return AssemblyVoteActionResult.KeyForTwoCandidates;
        return AssemblyVoteActionResult.Ok;
    }

    /// <summary>Where a vote sorts on its assembly's agenda; <see cref="AgendaVotes"/> sorts the same way.</summary>
    private static (int Order, Instant CreatedAt) AgendaPosition(AssemblyVote vote) =>
        (vote.AgendaOrder ?? int.MaxValue, vote.CreatedAt);

    private static List<AssemblyVoteOption> OptionsFor(Guid voteId, AssemblyVoteDraft draft) =>
        draft.Kind != AssemblyVoteKind.RankedChoice
            ? []
            : [.. draft.Options
                .Select(o => new AssemblyVoteOption
                {
                    Id = Guid.NewGuid(),
                    VoteId = voteId,
                    Order = o.Order,
                    Key = o.Key,
                    Label = new GovernanceLocalizedText(o.Label.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase)),
                    UserId = o.UserId,
                    Url = SafeInfoUrl(o.Url),
                })];

    /// <summary>How far ahead of closing the reminder goes out.</summary>
    private static readonly Duration ReminderLeadTime = Duration.FromHours(24);

    /// <summary>
    /// Best-effort: every caller has already persisted a terminal status with no retry, so a throw
    /// here would strand the audit and email work still owed. Logged and swallowed.
    /// </summary>
    private Task ClearOpenNotificationAsync(
        AssemblyVote vote, Guid? actorUserId, CancellationToken _) =>
        AfterTransitionAsync(
            "resolving the open-vote notification", vote.Id,
            ct => notificationResolve.ResolveBySourceKeyAsync(
                GovernanceNotificationSources.AssemblyVoteOpened, GovernanceNotificationSources.Key(vote.Id), actorUserId, ct));

    /// <summary>
    /// Runs a side effect after an irreversible, committed transition without letting a throw
    /// leave the audit entry, roster email or notification permanently missing.
    /// </summary>
    internal async Task AfterTransitionAsync(
        string what, Guid voteId, Func<CancellationToken, Task> work)
    {
        try
        {
            // Deliberately not the request's token: the change is committed, and an Admin closing
            // the tab must not cancel the roster's emails and notification with no retry.
            await work(CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogError(ex,
                "Assembly vote {VoteId}: {What} failed after the state change was committed.",
                voteId, what);
        }
    }

    /// <summary>
    /// Raises one in-app notification keyed to the vote, which closing later resolves, and
    /// emails everyone on the roster that the vote is open.
    /// </summary>
    /// <remarks>
    /// Per-recipient try/catch, as in Surveys' invite send: one bad address must not leave
    /// the rest of the electorate uninformed about a vote that is already open.
    /// </remarks>
    internal async Task NotifyRosterOpenedAsync(
        AssemblyVote vote, IReadOnlyList<AssemblyVoteRoster> roster, CancellationToken ct)
    {
        // The alert goes out before the emails: a stop or cancel mid-send resolves notifications
        // by source key, and a row that does not exist yet cannot be resolved. It is its own
        // post-transition step so a Notifications fault cannot also cost the roster its emails.
        await AfterTransitionAsync(
            "alerting the roster that the vote opened", vote.Id,
            token => EmitOpenedAlertAsync(vote, roster, token));

        await SendOpenedEmailsAsync(vote, roster, ct);
    }

    /// <summary>
    /// The in-app "cast your ballot" alert for a vote that has just opened. Emitted before
    /// the emails and only while the vote still takes ballots; see the caller for why.
    /// </summary>
    private async Task EmitOpenedAlertAsync(
        AssemblyVote vote, IReadOnlyList<AssemblyVoteRoster> roster, CancellationToken ct)
    {
        var userIds = roster.Where(r => r.UserId is not null).Select(r => r.UserId!.Value).ToList();
        if (userIds.Count > 0
            && await repository.GetByIdAsync(vote.Id, ct) is { } open
            && open.AcceptsBallotsAt(clock.GetCurrentInstant()))
        {
            try
            {
                var people = await users.GetUserInfosAsync(userIds, ct);
                userIds = [.. userIds.Select(id => people.GetValueOrDefault(id)?.Id ?? id).Distinct()];
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Assembly vote {VoteId}: recipient lookup failed; alerting the stored roster IDs", vote.Id);
            }

            await notifications.SendAsync(
                GovernanceNotificationSources.AssemblyVoteOpened,
                NotificationClass.Actionable,
                NotificationPriority.Normal,
                vote.Title.Resolve(vote.OfficialCulture, vote.OfficialCulture),
                userIds,
                actionUrl: VoteUrl(vote.Id),
                sourceKey: GovernanceNotificationSources.Key(vote.Id),
                cancellationToken: ct);

            // A stop or cancel landing between the check and the send resolves a key with no rows
            // yet, and no transaction spans two sections: re-read and resolve again (idempotent).
            if (await repository.GetByIdAsync(vote.Id, ct) is not { } after
                || !after.AcceptsBallotsAt(clock.GetCurrentInstant()))
            {
                await ClearOpenNotificationAsync(vote, null, ct);
            }
        }
    }

    /// <summary>
    /// Emails the roster that the vote is open, stamping every row of each human reached; an
    /// unstamped row is retried by the hourly sweep. Retry batches audit completed deliveries
    /// before propagating interruption.
    /// Takes the whole roster so a human with a stamped row is not mailed again through another.
    /// </summary>
    private async Task SendOpenedEmailsAsync(
        AssemblyVote vote, IReadOnlyList<AssemblyVoteRoster> roster, CancellationToken ct,
        ICollection<Exception>? failures = null)
    {
        // An agenda item's closing time is only a backstop, never a deadline to mail: its
        // electorate hears from OpenAgendaAsync once for the whole assembly instead.
        if (vote.GeneralAssemblyId is not null) return;

        var recipients = (await RecipientsAsync(roster, ct))
            .Where(r => r.Rows.All(row => row.NotifiedAt is null))
            .ToList();
        var notified = 0;

        try
        {
            foreach (var (rosterRow, rows, info, address, language) in recipients)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    // Re-read per recipient, with the clock: a stop, cancel or lapse mid-batch
                    // ends it rather than mailing the rest a deadline — or a vote — that no longer stands.
                    var sentAt = clock.GetCurrentInstant();
                    var current = await repository.GetByIdAsync(vote.Id, ct);
                    if (current is null || !current.AcceptsBallotsAt(sentAt)) break;
                    var closesAt = AssemblyVotePresentation.ClosingLocal(current.ClosesAt, orgTimeZone.Zone);

                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        await email.SendAsync(
                            WithRosterDeliveryId(messages.AssemblyVoteOpened(
                                info.Id,
                                address,
                                info.BurnerName,
                                EmailTitle(current, language),
                                closesAt,
                                rosterRow.IsOfficial,
                                VoteUrl(vote.Id),
                                language), rows, current.ClosesAt),
                            CancellationToken.None);

                        // Stamped per row immediately, so a batch dying halfway does not earn the whole
                        // roster a duplicate; conditional on the deadline this email named.
                        await repository.StampNotifiedAsync(
                            [.. rows.Select(r => r.Id)], clock.GetCurrentInstant(), CancellationToken.None);
                        notified++;
                    }
                    catch (OperationCanceledException ex)
                    {
                        throw new InvalidOperationException(ex.Message, ex);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    failures?.Add(ex);
                    logger.LogError(ex,
                        "Failed to send the vote-opened email for assembly vote {VoteId} to roster row {RosterId}.",
                        vote.Id, rosterRow.Id);
                }
            }
        }
        finally
        {
            // Retry calls collect failures and owe a job audit, including interrupted batches.
            if (failures is not null && notified > 0)
                await audit.LogAsync(
                    GovernanceAuditActions.AssemblyVoteOpened, GovernanceAuditSubjectTypes.AssemblyVote, vote.Id,
                    $"Re-sent the opening email for assembly vote {vote.Id} to {notified} roster member(s) "
                    + "the first send never reached.", LapseJobName);
        }
    }

    // Row order cannot change retry identity.
    private static EmailMessage WithRosterDeliveryId(
        EmailMessage message, IReadOnlyList<AssemblyVoteRoster> rows, Instant closesAt)
    {
        var rosterId = rows.Min(row => row.Id);
        var key = string.Create(CultureInfo.InvariantCulture,
            $"{message.TemplateName}:{rosterId:N}:{closesAt.ToUnixTimeTicks()}");
        return message with
        {
            DeliveryId = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16)),
        };
    }

    /// <summary>
    /// Bounded for the email subject (varchar(1000)): only bites on a draft written before
    /// title validation existed, where it would otherwise throw after the vote opened.
    /// </summary>
    private string EmailTitle(AssemblyVote vote, string language) =>
        vote.Title.Resolve(language, vote.OfficialCulture).Truncate(MaxTitleLength, "…");


    private async Task NotifyRosterCancelledAsync(AssemblyVote vote, CancellationToken ct)
    {
        var roster = await repository.GetRosterAsync(vote.Id, ct);
        var recipients = await RecipientsAsync(roster, ct);

        foreach (var (rosterRow, _, info, address, language) in recipients)
        {
            try
            {
                await email.SendAsync(
                    messages.AssemblyVoteCancelled(
                        info.Id,
                        address,
                        info.BurnerName,
                        EmailTitle(vote, language),
                        vote.CancelReason ?? string.Empty,
                        language),
                    ct);
            }
            catch (Exception ex)
            {
                logger.LogError(ex,
                    "Failed to send the vote-cancelled email for assembly vote {VoteId} to roster row {RosterId}.",
                    vote.Id, rosterRow.Id);
            }
        }
    }

    /// <summary>
    /// One recipient per human on the roster, with every row that resolved to them; rows with no
    /// address drop out. Always fed the whole roster: the decision to mail is taken over the group.
    /// </summary>
    /// <remarks>
    /// Users resolves a merged-away id forward to the survivor, so the member is mailed where they
    /// read. Every row in a group is stamped, or that member is mailed again next sweep.
    /// </remarks>
    private async Task<List<(AssemblyVoteRoster Roster, IReadOnlyList<AssemblyVoteRoster> Rows, UserInfo Info, string Address, string Language)>>
        RecipientsAsync(IReadOnlyList<AssemblyVoteRoster> roster, CancellationToken ct)
    {
        var userIds = roster.Where(r => r.UserId is not null).Select(r => r.UserId!.Value).Distinct().ToList();
        if (userIds.Count == 0) return [];

        var infos = await users.GetUserInfosAsync(userIds, ct);

        return [.. roster
            .Where(r => r.UserId is not null
                && infos.TryGetValue(r.UserId.Value, out var info) && !info.IsTombstone
                && !string.IsNullOrWhiteSpace(info.Email))
            .GroupBy(r => infos[r.UserId!.Value].Id)
            .Select(g =>
            {
                var representative = g.FirstOrDefault(r => r.IsOfficial) ?? g.First();
                var info = infos[representative.UserId!.Value];
                return (
                    representative,
                    (IReadOnlyList<AssemblyVoteRoster>)[.. g],
                    info,
                    info.Email!,
                    info.PreferredLanguage.IsSupportedCultureCode()
                        ? info.PreferredLanguage : CultureCatalog.DefaultCultureCode);
            })];
    }

    private static string VoteUrl(Guid voteId) =>
        $"/Governance/Votes/{voteId}";

    /// <summary>
    /// Re-sends the vote-opened email to roster rows it never reached. The Open transition is
    /// committed before the emails go out, so a send that threw informs nobody and nothing
    /// else ever looks at the unstamped row — an electorate that does not know the vote exists.
    /// </summary>
    /// <remarks>
    /// A row with no reachable address — anonymized, or no notification email — is never
    /// stamped and so is retried every sweep. That costs one in-memory roster read while the
    /// vote is open, and a row that becomes reachable gets the email it missed.
    /// </remarks>
    internal async Task RetryOpenedEmailsAsync(
        AssemblyVote vote, ICollection<Exception> failures, CancellationToken ct)
    {
        if (vote.Status != AssemblyVoteStatus.Open) return;

        var roster = await repository.GetRosterAsync(vote.Id, ct);
        if (roster.All(r => r.NotifiedAt is not null)) return;

        // The whole roster, not the unstamped rows: a human holding a stamped row and an
        // unstamped one was reached, and the send decides that over all their rows.
        await SendOpenedEmailsAsync(vote, roster, ct, failures);
    }

    /// <summary>
    /// Sends the T-24h reminder to roster members who have not voted, stamping each row so
    /// the reminder cannot repeat however often the job runs, and auditing the batch that
    /// was delivered under the job actor.
    /// </summary>
    internal async Task SendRemindersAsync(Instant now, ICollection<Exception> failures, CancellationToken ct)
    {
        var due = await repository.GetOpenVotesClosingBetweenAsync(now, now + ReminderLeadTime, ct);

        // An agenda item ends when the Board stops it at the assembly; its closing time is a backstop.
        foreach (var vote in due.Where(v => v.GeneralAssemblyId is null))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await SendVoteRemindersAsync(vote, failures, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                failures.Add(ex);
                logger.LogError(ex, "Failed to prepare assembly vote {VoteId} reminders.", vote.Id);
            }
        }

        // Its agenda items have no deadline to mail, so a General Assembly's electorate is
        // reminded once in the 24 hours before it starts.
        foreach (var assembly in (await repository.GetAssembliesAsync(ct))
                     .Where(a => a.StartsAt > now && a.StartsAt <= now + ReminderLeadTime))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await SendAssemblyRemindersAsync(assembly, failures, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                failures.Add(ex);
                logger.LogError(ex, "Failed to prepare General Assembly {AssemblyId} reminders.", assembly.Id);
            }
        }
    }

    /// <summary>
    /// One email per human listing the open items of the assembly they have not voted on. Every
    /// row of a reminded human is stamped, so nobody is reminded twice for one assembly.
    /// </summary>
    private async Task SendAssemblyRemindersAsync(
        GeneralAssembly assembly, ICollection<Exception> failures, CancellationToken ct)
    {
        var items = AgendaVotes(await repository.GetAllAsync(ct), assembly.Id)
            .Where(v => v.Status == AssemblyVoteStatus.Open)
            .ToList();
        if (items.Count == 0) return;

        var roster = new List<AssemblyVoteRoster>();
        foreach (var item in items)
        {
            roster.AddRange(await repository.GetRosterAsync(item.Id, ct));
        }

        var startsAt = assembly.StartsAt.InZone(orgTimeZone.Zone).LocalDateTime;
        var reminded = 0;
        try
        {
            foreach (var (rosterRow, rows, info, address, language) in await RecipientsAsync(roster, ct))
            {
                ct.ThrowIfCancellationRequested();
                if (rows.Any(r => r.ReminderSentAt is not null)) continue;

                try
                {
                    var unvoted = new List<string>();
                    foreach (var item in items)
                    {
                        var itemRows = rows.Where(r => r.VoteId == item.Id && r.NotifiedAt is not null).ToList();
                        if (itemRows.Count > 0 && !await HasBallotOnAnyRowAsync(item.Id, itemRows, ct))
                            unvoted.Add(EmailTitle(item, language));
                    }
                    if (unvoted.Count == 0) continue;

                    var message = messages.GeneralAssemblyVoteReminder(
                        info.Id, address, info.BurnerName, startsAt, unvoted, rosterRow.IsOfficial,
                        VoteFlowUrl(assembly.Id), language);
                    await email.SendAsync(WithContentDeliveryId(message, assembly.Id, info.Id), CancellationToken.None);
                    await repository.StampReminderSentAsync(
                        [.. rows.Select(r => r.Id)], clock.GetCurrentInstant(), CancellationToken.None);
                    reminded++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    failures.Add(ex);
                    logger.LogError(ex,
                        "Failed to send the General Assembly {AssemblyId} reminder to user {UserId}.",
                        assembly.Id, info.Id);
                }
            }
        }
        finally
        {
            if (reminded > 0)
            {
                await audit.LogAsync(
                    GovernanceAuditActions.AssemblyVoteRemindersSent, GovernanceAuditSubjectTypes.GeneralAssembly, assembly.Id,
                    $"Reminded {reminded} member(s) who had not voted on every open item of the General Assembly of "
                    + $"{assembly.StartsAt.ToIso8601()}.",
                    LapseJobName);
            }
        }
    }

    private async Task SendVoteRemindersAsync(
        AssemblyVote vote, ICollection<Exception> failures, CancellationToken ct)
    {
        var pending = await repository.GetRosterNeedingReminderAsync(vote.Id, ct);
        if (pending.Count == 0) return;

        // Grouped over the whole roster: a human with one voted or reminded row and one blank
        // row is left alone, or a member who voted is told they have not.
        var pendingIds = pending.Select(r => r.Id).ToHashSet();
        var recipients = (await RecipientsAsync(await repository.GetRosterAsync(vote.Id, ct), ct))
            .Where(r => r.Rows.All(row => pendingIds.Contains(row.Id)))
            .ToList();
        var reminded = new List<Guid>(recipients.Count);

        try
        {
            foreach (var (rosterRow, rows, info, address, language) in recipients)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    // Eligibility is re-read per recipient, not trusted from the list: sending
                    // the whole roster takes long enough for somebody to vote, or for an Admin to
                    // stop or cancel the vote, and "you have not voted and the vote closes
                    // soon" is wrong in each case — all but the first for everybody left.
                    var current = await repository.GetByIdAsync(vote.Id, ct);
                    if (current is null || current.Status != AssemblyVoteStatus.Open) break;

                    // The clock per recipient, read after the vote: a lapse mid-batch stops the
                    // mailing.
                    var sentAt = clock.GetCurrentInstant();

                    // The deadline from that same read: a lapse mid-batch ends the mailing.
                    if (current.ClosesAt <= sentAt || current.ClosesAt > sentAt + ReminderLeadTime) break;
                    var closesAt = AssemblyVotePresentation.ClosingLocal(current.ClosesAt, orgTimeZone.Zone);

                    // Over every row the human holds: a ballot cast mid-batch lands on whichever
                    // of their rows EffectiveRosterAsync resolved them to.
                    if (await HasBallotOnAnyRowAsync(vote.Id, rows, ct))
                    {
                        continue;
                    }

                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        await email.SendAsync(
                            WithRosterDeliveryId(messages.AssemblyVoteReminder(
                                info.Id,
                                address,
                                info.BurnerName,
                                EmailTitle(current, language),
                                closesAt,
                                rosterRow.IsOfficial,
                                VoteUrl(vote.Id),
                                language), rows, current.ClosesAt),
                            CancellationToken.None);

                        // Stamped per row immediately, conditional on the deadline this email named.
                        await repository.StampReminderSentAsync(
                            [.. rows.Select(r => r.Id)], sentAt, CancellationToken.None);
                        // One entry per human, not per row: every row of a merge chain is stamped,
                        // but the member behind them got one email and the audit count says members.
                        reminded.Add(rosterRow.Id);
                    }
                    catch (OperationCanceledException ex)
                    {
                        throw new InvalidOperationException(ex.Message, ex);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    failures.Add(ex);
                    logger.LogError(ex,
                        "Failed to send the vote reminder for assembly vote {VoteId} to roster row {RosterId}.",
                        vote.Id, rosterRow.Id);
                }
            }
        }
        finally
        {
            if (reminded.Count > 0)
            {
                // The count actually delivered: a send that threw is unstamped and retried.
                await audit.LogAsync(
                    GovernanceAuditActions.AssemblyVoteRemindersSent, GovernanceAuditSubjectTypes.AssemblyVote, vote.Id,
                    $"Sent the closing reminder for assembly vote {vote.Id} to {reminded.Count} roster member(s).",
                    LapseJobName);
            }
        }
    }

    private async Task<bool> HasBallotOnAnyRowAsync(
        Guid voteId, IReadOnlyList<AssemblyVoteRoster> rows, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            if (await repository.GetBallotForRosterAsync(voteId, row.Id, ct) is not null) return true;
        }
        return false;
    }

    public async Task<IReadOnlyList<Guid>> GetOutstandingVotesAsync(Guid userId, CancellationToken ct)
    {
        var votes = await repository.GetAllAsync(ct);
        var now = clock.GetCurrentInstant();
        var outstanding = new List<Guid>();
        var chainIds = (await users.GetUserInfoAsync(userId, ct))?.AllUserIds ?? [userId];
        foreach (var vote in votes.Where(v => v.AcceptsBallotsAt(now)))
        {
            var roster = await EffectiveRosterAsync(vote.Id, userId, ct, chainIds);
            if (roster is not null && await repository.GetBallotForRosterAsync(vote.Id, roster.Id, ct) is null)
                outstanding.Add(vote.Id);
        }
        return outstanding;
    }

    public async Task<IReadOnlyList<AssemblyVoteListItem>> GetVotesForMemberAsync(
        Guid userId, CancellationToken ct = default)
    {
        var votes = await SettleAllAsync(ct);
        var items = new List<AssemblyVoteListItem>(votes.Count);

        // Members never see a draft. Chain ids are resolved once for the whole list: a member
        // with no roster row of their own is the common case, and exactly the one that has to ask.
        var chainIds = (await users.GetUserInfoAsync(userId, ct))?.AllUserIds ?? [userId];

        foreach (var vote in votes.Where(v => v.Status != AssemblyVoteStatus.Draft))
        {
            var roster = await EffectiveRosterAsync(vote.Id, userId, ct, chainIds);
            var ballot = roster is null
                ? null
                : await repository.GetBallotForRosterAsync(vote.Id, roster.Id, ct);

            items.Add(await BuildListItemAsync(vote, roster is not null, ballot is not null, ct));
        }

        return items;
    }

    private async Task<AssemblyVoteListItem> BuildListItemAsync(
        AssemblyVote vote, bool isOnRoster, bool hasBallot, CancellationToken ct) => new(
            vote.Id,
            Resolve(vote.Title, vote.OfficialCulture),
            vote.Status,
            vote.ClosesAt,
            isOnRoster,
            hasBallot,
            await repository.GetParticipationAsync(vote.Id, ct),
            vote.GeneralAssemblyId,
            vote.AgendaOrder);

    public async Task<AssemblyVoteDetail?> GetVoteForMemberAsync(
        Guid voteId, Guid userId, CancellationToken ct = default)
    {
        var vote = await SettleAsync(voteId, ct);
        if (vote is null) return null;
        // Same rule as the list: a draft's id is not a back door to its official text.
        if (vote.Status == AssemblyVoteStatus.Draft) return null;

        var roster = await EffectiveRosterAsync(voteId, userId, ct);
        var ballot = roster is null
            ? null
            : await repository.GetBallotForRosterAsync(voteId, roster.Id, ct);

        return await DetailAsync(vote, roster, ballot, ct);
    }

    /// <summary>
    /// Builds the page model shared by the vote page and the results page. Carries the
    /// viewer's own ballot but never anyone else's, and never a tally.
    /// </summary>
    private async Task<AssemblyVoteDetail> DetailAsync(
        AssemblyVote vote,
        AssemblyVoteRoster? roster,
        AssemblyBallot? ballot,
        CancellationToken ct)
    {
        var culture = CultureInfo.CurrentUICulture.Name;
        var now = clock.GetCurrentInstant();

        return new AssemblyVoteDetail(
            vote.Id,
            Resolve(vote.Title, vote.OfficialCulture),
            Resolve(vote.OfficialText, vote.OfficialCulture),
            vote.OfficialCulture,
            // Only when the viewer's culture was actually authored: Resolve falls back to the
            // official text, and labelling the binding text "a translation" would be wrong.
            IsTranslation: vote.OfficialText.HasCulture(culture)
                           && !culture.Equals(vote.OfficialCulture, StringComparison.OrdinalIgnoreCase),
            AssemblyVoteService.SafeInfoUrl(vote.InfoUrl),
            vote.Kind,
            vote.RequiredMajority,
            vote.Status,
            vote.ClosesAt,
            vote.ClosedAt,
            vote.CancelReason,
            IsOnRoster: roster is not null,
            IsOfficial: roster?.IsOfficial ?? false,
            CanCastBallot: roster is not null && vote.AcceptsBallotsAt(now),
            [.. vote.Options
                .Select(o => new AssemblyVoteOptionView(
                    o.Key, Resolve(o.Label, vote.OfficialCulture), o.Order, o.UserId, SafeInfoUrl(o.Url)))],
            ballot is null ? null : BallotView(ballot),
            await repository.GetParticipationAsync(vote.Id, ct),
            vote.GeneralAssemblyId,
            vote.Seats);
    }

    private static AssemblyBallotView BallotView(AssemblyBallot ballot) =>
        new(ballot.Choice,
            ballot.Ranking,
            ballot.Revision,
            ballot.UpdatedAt,
            [.. ballot.History
                .OrderBy(h => h.Revision)
                .Select(h => new AssemblyBallotRevisionView(
                    h.Revision, h.Choice, h.Ranking, h.RecordedAt))]);

    public async Task<BallotSubmissionOutcome> CastBallotAsync(
        Guid voteId,
        Guid userId,
        AssemblyBallotChoice choice,
        IReadOnlyList<string>? ranking,
        CancellationToken ct = default)
    {
        var vote = await SettleAsync(voteId, ct);
        if (vote is null) return BallotSubmissionOutcome.NotFound;

        var now = clock.GetCurrentInstant();
        if (!vote.AcceptsBallotsAt(now)) return BallotSubmissionOutcome.VoteNotOpen;

        // Entitlement comes from the frozen roster, never from the member's tier today: a
        // member who lost their term mid-vote keeps the ballot the roster granted them.
        var roster = await EffectiveRosterAsync(voteId, userId, ct);
        if (roster is null) return BallotSubmissionOutcome.NotOnRoster;

        if (!TryNormalizeBallot(vote, ref choice, ranking, out var normalizedRanking))
        {
            return BallotSubmissionOutcome.InvalidBallot;
        }

        var ballot = await repository.UpsertBallotAsync(
            voteId, roster.Id, choice, normalizedRanking, now, ct);

        // The vote closed while this submission was in flight. Nothing was written, and the
        // member is told so rather than being shown a "recorded" they would not find in the
        // published result.
        if (ballot is null) return BallotSubmissionOutcome.VoteNotOpen;

        // First cast vs change comes from the revision the locked upsert assigned: two first
        // ballots can both read none. Neither entry records the choice, and the entity is the vote,
        // never the ballot — audit rows outlive erasure, so a ballot id would re-link the person.
        await audit.LogAsync(
            ballot.Revision == 1 ? GovernanceAuditActions.AssemblyBallotCast : GovernanceAuditActions.AssemblyBallotChanged,
            GovernanceAuditSubjectTypes.AssemblyVote,
            voteId,
            ballot.Revision == 1
                ? $"Cast a ballot on assembly vote {voteId} (revision {ballot.Revision})."
                : $"Changed their ballot on assembly vote {voteId} (revision {ballot.Revision}).",
            userId);

        await AfterTransitionAsync(
            "resolving the voter's open-vote notification", voteId,
            token => notificationResolve.ResolveBySourceAsync(
                userId, GovernanceNotificationSources.AssemblyVoteOpened, token, sourceKey: GovernanceNotificationSources.Key(voteId)));

        return BallotSubmissionOutcome.Recorded;
    }

    /// <summary>
    /// Validates a submitted ballot against the vote's kind and options, and reduces a
    /// ranked ballot to the ordered key list the counting rules expect.
    /// </summary>
    /// <remarks>
    /// Rejects a choice that does not belong to the vote's kind, an unknown option key, and
    /// a duplicate key. A partial ranking is accepted — unranked options are simply never
    /// preferred — and so is an Abstain on a ranked vote.
    /// </remarks>
    private static bool TryNormalizeBallot(
        AssemblyVote vote,
        ref AssemblyBallotChoice choice,
        IReadOnlyList<string>? ranking,
        out IReadOnlyList<string>? normalized)
    {
        normalized = null;

        if (vote.Kind == AssemblyVoteKind.YesNo)
        {
            return choice is AssemblyBallotChoice.Yes
                or AssemblyBallotChoice.No
                or AssemblyBallotChoice.Abstain;
        }

        if (choice == AssemblyBallotChoice.Abstain) return true;

        // A lone candidate is voted for or against, not ranked: Yes ranks them, No leaves them off.
        if (vote.Options.Count == 1 && choice is AssemblyBallotChoice.Yes or AssemblyBallotChoice.No)
        {
            normalized = choice == AssemblyBallotChoice.Yes ? [vote.Options.First().Key] : [];
            choice = AssemblyBallotChoice.Ranked;
            return true;
        }

        if (choice != AssemblyBallotChoice.Ranked) return false;
        if (ranking is null || ranking.Count == 0) return false;

        var keys = vote.Options.Select(o => o.Key).ToHashSet(StringComparer.Ordinal);
        if (ranking.Any(k => !keys.Contains(k))) return false;
        if (ranking.Distinct(StringComparer.Ordinal).Count() != ranking.Count) return false;

        normalized = ranking;
        return true;
    }

    private static string Resolve(GovernanceLocalizedText text, string officialCulture) =>
        text.Resolve(CultureInfo.CurrentUICulture.Name, officialCulture);

    /// <summary>
    /// The roster row entitling this human: their own, or one left on an account merged into
    /// theirs. A row already carrying a ballot wins, so a human enrolled twice amends their ballot
    /// rather than casting a second; two ballot-bearing rows resolve to the first by id.
    /// </summary>
    private async Task<AssemblyVoteRoster?> EffectiveRosterAsync(
        Guid voteId, Guid userId, CancellationToken ct, IReadOnlyList<Guid>? chainIds = null)
    {
        // Every id the human has held: the resolved record's own id first and the archived
        // ids after it in id order, not set enumeration order, which comes out of a cache
        // and is not stable, and which row a member is shown must not vary between reads.
        chainIds ??= (await users.GetUserInfoAsync(userId, ct))?.AllUserIds ?? [userId];
        if (chainIds.Count == 1) return await repository.GetRosterRowAsync(voteId, chainIds[0], ct);

        var candidates = new List<AssemblyVoteRoster>(chainIds.Count);
        foreach (var id in chainIds)
        {
            if (await repository.GetRosterRowAsync(voteId, id, ct) is { } row)
            {
                candidates.Add(row);
            }
        }

        if (candidates.Count <= 1) return candidates.FirstOrDefault();

        foreach (var candidate in candidates)
        {
            if (await repository.GetBallotForRosterAsync(voteId, candidate.Id, ct) is not null)
            {
                return candidate;
            }
        }

        return candidates[0];
    }

    /// <summary>
    /// Counts the vote's ballots into a storable result: the official audience always, the
    /// indicative audience separately when the vote has one. The two are never merged.
    /// </summary>
    private async Task<AssemblyVoteResult> ComputeResultAsync(AssemblyVote vote, CancellationToken ct)
    {
        var roster = await repository.GetRosterAsync(vote.Id, ct);
        var ballots = await repository.GetBallotsAsync(vote.Id, ct);
        var byRoster = ballots.ToDictionary(b => b.RosterId);

        var official = Tally(vote, [.. roster.Where(r => r.IsOfficial)], byRoster);
        var indicative = vote.IndicativeAudience == IndicativeAudience.None
            ? null
            : Tally(vote, [.. roster.Where(r => !r.IsOfficial)], byRoster);

        return new AssemblyVoteResult(
            official,
            indicative,
            vote.Kind == AssemblyVoteKind.YesNo
                ? AssemblyVoteMethod.YesNo
                : AssemblyVoteMethod.RankedPairs,
            clock.GetCurrentInstant());
    }

    private static AssemblyVoteAudienceResult Tally(
        AssemblyVote vote,
        IReadOnlyList<AssemblyVoteRoster> audience,
        Dictionary<Guid, AssemblyBallot> ballotsByRoster)
    {
        var cast = audience
            .Select(r => ballotsByRoster.GetValueOrDefault(r.Id))
            .OfType<AssemblyBallot>()
            .Select(b => new AssemblyVoteCounting.CountableBallot(
                // Shredding needs a stored result first, so a shredded ballot never reaches a count.
                b.Choice ?? throw new InvalidOperationException($"Ballot {b.Id} was shredded and cannot be counted."),
                b.Ranking))
            .ToList();

        if (vote.Kind == AssemblyVoteKind.YesNo)
        {
            var (tally, verdict) = AssemblyVoteCounting.CountYesNo(cast, vote.RequiredMajority);
            return new AssemblyVoteAudienceResult(
                audience.Count, cast.Count, tally, null, null, verdict, []);
        }

        var options = OptionKeys(vote);
        var pairs = AssemblyVoteCounting.CountPairs(cast, options);
        var support = AssemblyVoteCounting.CountSupport(cast, options);
        var alone = AssemblyVoteCounting.Elect(pairs, support, options, vote.Seats ?? 1, new HashSet<string>(StringComparer.Ordinal));

        return new AssemblyVoteAudienceResult(
            audience.Count, cast.Count, null, null, null,
            alone.TiedSeats > 0 ? AssemblyVoteVerdict.Tie
            : alone.Elected.Count == 0 ? AssemblyVoteVerdict.Failed
            : AssemblyVoteVerdict.Passed, [],
            pairs, cast.Count(b => b.Choice == AssemblyBallotChoice.Abstain), support);
    }

    private static List<string> OptionKeys(AssemblyVote vote) =>
        [.. vote.Options.OrderBy(o => o.Order).Select(o => o.Key)];

    /// <summary>
    /// Who a ranked-pairs vote elects, per audience, after the earlier ranked items of its assembly
    /// (<paramref name="agenda"/>: every vote, settled). Each audience runs its own chain; an earlier
    /// item with no indicative audience lends the indicative chain its official winners.
    /// </summary>
    private static AssemblyElections? Elections(
        AssemblyVote vote, AssemblyVoteResult result, IReadOnlyList<AssemblyVote> agenda)
    {
        if (result.Method != AssemblyVoteMethod.RankedPairs) return null;

        var earlier = vote.GeneralAssemblyId is { } assemblyId
            ? AgendaVotes(agenda, assemblyId)
                .TakeWhile(v => v.Id != vote.Id)
                .Where(v => v.Kind == AssemblyVoteKind.RankedChoice && v.Status != AssemblyVoteStatus.Cancelled)
                .Select(v => (Vote: v, Result: v.Status == AssemblyVoteStatus.Closed && v.ResultJson is { } json
                    ? JsonSerializer.Deserialize<AssemblyVoteResult>(json, ResultJsonOptions)
                    : null))
                .ToList()
            : [];

        AssemblyVoteCounting.ChainItem Item(AssemblyVote v, AssemblyVoteAudienceResult? audience) =>
            new(new ChainTitle(Resolve(v.Title, v.OfficialCulture), v.Title.Resolve(v.OfficialCulture, v.OfficialCulture)),
                audience, OptionKeys(v), v.Seats ?? 1);

        var official = AssemblyVoteCounting.ElectInChain(
            [.. earlier.Select(e => Item(e.Vote, e.Result?.Official))], Item(vote, result.Official));
        var indicative = result.Indicative is { } own
            ? AssemblyVoteCounting.ElectInChain(
                [.. earlier.Select(e => Item(e.Vote, e.Result is { } r ? r.Indicative ?? r.Official : null))],
                Item(vote, own))
            : null;

        return new AssemblyElections(official, indicative);
    }

    private async Task<IReadOnlyList<AssemblyVotePeekView>> PeekViewsAsync(
        Guid voteId, CancellationToken ct)
    {
        var peeks = await repository.GetPeeksAsync(voteId, ct);
        if (peeks.Count == 0) return [];

        return [.. peeks
            .Select(p => new AssemblyVotePeekView(
                p.AdminUserId,
                p.PeekedAt))];
    }

    /// <summary>
    /// The name of the admin who stopped the vote, for the acta. Null when the vote lapsed
    /// at its announced time (nobody closed it) or when the account no longer resolves —
    /// the acta says "an administrator" then rather than inventing a name.
    /// </summary>
    private async Task<string?> ClosedByNameAsync(AssemblyVote vote, CancellationToken ct)
    {
        if (vote.ClosedByUserId is not { } closerId) return null;
        var infos = await users.GetUserInfosAsync([closerId], ct);
        return infos.TryGetValue(closerId, out var info) ? info.BurnerName : null;
    }

    /// <summary>
    /// Snapshots who may vote, at this instant, from Governance's own data: active Approved
    /// Asociado terms and the active Board role holders as official, plus the configured
    /// indicative audience.
    /// </summary>
    /// <remarks>
    /// Board members are de facto Asociados and sit on the official roster whatever their
    /// recorded membership tier says. A person reachable through more than one source gets exactly one
    /// row, official if any source made them official.
    /// </remarks>
    private async Task<List<AssemblyVoteRoster>> BuildRosterAsync(
        AssemblyVote vote, CancellationToken ct)
    {
        var today = clock.GetCurrentInstant().InUtc().Date;

        var asociados = await applications.GetActiveApprovedTierUserIdsAsync(
            MembershipTier.Asociado, today, ct);
        var board = await roleAssignments.GetActiveUserIdsInRoleAsync(RoleNames.Board, ct);

        var tiers = new Dictionary<Guid, MembershipTier>();
        var official = new HashSet<Guid>();
        var indicative = new HashSet<Guid>();
        var boardMembers = board.ToHashSet();

        foreach (var id in asociados)
        {
            official.Add(id);
            tiers[id] = MembershipTier.Asociado;
        }

        foreach (var id in boardMembers)
        {
            official.Add(id);
            tiers.TryAdd(id, MembershipTier.Asociado);
        }

        if (vote.IndicativeAudience is IndicativeAudience.Colaboradores or IndicativeAudience.AllMembers)
        {
            var colaboradores = await applications.GetActiveApprovedTierUserIdsAsync(
                MembershipTier.Colaborador, today, ct);
            foreach (var id in colaboradores.Where(id => !official.Contains(id)))
            {
                indicative.Add(id);
                tiers.TryAdd(id, MembershipTier.Colaborador);
            }
        }

        if (vote.IndicativeAudience == IndicativeAudience.AllMembers)
        {
            var volunteers = await teams.GetTeamAsync(SystemTeamIds.Volunteers, ct);
            foreach (var member in volunteers?.Members ?? [])
            {
                if (official.Contains(member.UserId) || indicative.Contains(member.UserId)) continue;
                indicative.Add(member.UserId);
                tiers.TryAdd(member.UserId, MembershipTier.Volunteer);
            }
        }

        // A suspended or deleted account keeps no entitlement: the roster is who could vote
        // when it was frozen, and an inactive account could not.
        var candidates = official.Concat(indicative).ToList();
        var infos = await users.GetUserInfosAsync(candidates, ct);

        return [.. candidates
            .Where(id => infos.TryGetValue(id, out var info) && info.State == UserState.Active)
            .Select(id => new AssemblyVoteRoster
            {
                Id = Guid.NewGuid(),
                VoteId = vote.Id,
                UserId = id,
                Tier = tiers.GetValueOrDefault(id, MembershipTier.Volunteer),
                IsBoardMember = boardMembers.Contains(id),
                IsOfficial = official.Contains(id),
            })];
    }

    /// <summary>
    /// How long a Closed vote with no stored tally is left alone before a read treats it as
    /// interrupted and finishes it. Long enough that a close still running its own tail is
    /// never mistaken for a dead one; short enough that a real interruption is repaired by
    /// the next read or the next hourly sweep.
    /// </summary>
    private static readonly Duration InterruptedCloseGrace = Duration.FromMinutes(5);

    /// <summary>
    /// Loads a vote and closes it first if its deadline has passed, so no caller can ever
    /// observe an Open vote that should be Closed.
    /// </summary>
    private async Task<AssemblyVote?> SettleAsync(Guid voteId, CancellationToken ct)
    {
        var vote = await repository.GetByIdAsync(voteId, ct);
        if (vote is null) return null;

        return await SettleOneAsync(vote, ct);
    }

    /// <summary>
    /// Brings one already-loaded vote up to date: closes it if its deadline has passed, and
    /// finishes a close that was interrupted after its status went down. Returns the vote as
    /// it now stands — which is not always the one passed in, because a close that loses to
    /// somebody else's transition leaves this object stamped Closed in memory only.
    /// </summary>
    private async Task<AssemblyVote> SettleOneAsync(AssemblyVote vote, CancellationToken ct)
    {
        var now = clock.GetCurrentInstant();
        if (vote.Status != AssemblyVoteStatus.Open || now < vote.ClosesAt)
        {
            await FinishInterruptedCloseAsync(vote, ct);
            return vote;
        }

        if (await CloseAsync(vote, closedByUserId: null, ct))
        {
            return vote;
        }

        // Refused: another close landed first. CloseAsync already
        // stamped this object Closed, so the row, not this object, is the truth.
        return await repository.GetByIdAsync(vote.Id, ct) ?? vote;
    }

    /// <summary>
    /// Closure writes the status first and everything else second (see <see cref="CloseAsync"/>).
    /// A process that died in between left a vote that is closed but has no result, no retired
    /// notification and no audit entry; whoever looks next finishes all three. Who closed it is
    /// already persisted, so the replay attributes it exactly as the original would have.
    /// </summary>
    private async Task FinishInterruptedCloseAsync(AssemblyVote vote, CancellationToken ct)
    {
        if (vote.Status != AssemblyVoteStatus.Closed || vote.ResultJson is not null) return;

        // A close that committed its status seconds ago is still running its own tail; only one
        // that has stood past the grace period is taken over, or the audit entry would duplicate.
        var readAt = vote.UpdatedAt;
        if (clock.GetCurrentInstant() < readAt + InterruptedCloseGrace) return;

        // And two readers arriving after that are still two. Bumping UpdatedAt from the value
        // each of them read is the claim: exactly one write lands, and the loser leaves the
        // tail to the winner.
        vote.UpdatedAt = clock.GetCurrentInstant();
        if (!await repository.UpdateAsync(vote, AssemblyVoteStatus.Closed, readAt, ct)) return;

        await FinishCloseAsync(vote, ct);
    }

    private async Task<IReadOnlyList<AssemblyVote>> SettleAllAsync(CancellationToken ct)
    {
        var votes = await repository.GetAllAsync(ct);

        var settled = new List<AssemblyVote>(votes.Count);
        foreach (var vote in votes)
        {
            settled.Add(await SettleOneAsync(vote, ct));
        }

        return settled;
    }

    /// <summary>
    /// The single close path: computes the result once, stores it on the vote, resolves the
    /// open-vote notification, and audits. Every way a vote can close funnels through here
    /// so a closed vote always has exactly one stored result.
    /// </summary>
    private async Task<bool> CloseAsync(AssemblyVote vote, Guid? closedByUserId, CancellationToken ct)
    {
        var now = clock.GetCurrentInstant();

        vote.Status = AssemblyVoteStatus.Closed;
        // A lapsed vote closed at its announced time, whenever it was noticed; the acta prints
        // ClosedAt into the legal summary. An Admin Stop really does close it now.
        vote.ClosedAt = closedByUserId is null ? vote.ClosesAt : now;
        vote.ClosedByUserId = closedByUserId;
        vote.UpdatedAt = now;

        // The status is persisted *before* the ballots are read: from that commit on,
        // UpsertBallotAsync refuses, so every accepted ballot is in the table when counting looks.
        // Refused means another actor closed first and owns the whole tail.
        if (!await repository.UpdateAsync(vote, AssemblyVoteStatus.Open, ct: ct)) return false;

        await FinishCloseAsync(vote, ct);
        return true;
    }

    /// <summary>
    /// Everything a close owes after its status is down; <see cref="SettleAsync"/> replays it. The
    /// stored result is written last because its absence is what the replay looks for: the worst a
    /// crash costs is a duplicate close entry, never a missing one.
    /// </summary>
    private async Task FinishCloseAsync(AssemblyVote vote, CancellationToken ct)
    {
        var closedByUserId = vote.ClosedByUserId;
        await ClearOpenNotificationAsync(vote, closedByUserId, ct);

        if (closedByUserId is { } actor)
        {
            await audit.LogAsync(
                GovernanceAuditActions.AssemblyVoteStopped, GovernanceAuditSubjectTypes.AssemblyVote, vote.Id,
                $"Stopped assembly vote {vote.Id} before its announced closing time.", actor);
        }
        else
        {
            await audit.LogAsync(
                GovernanceAuditActions.AssemblyVoteClosed, GovernanceAuditSubjectTypes.AssemblyVote, vote.Id,
                $"Assembly vote {vote.Id} closed automatically at its announced time.", LapseJobName);
        }

        // Earlier revisions are never counted; members asked that their votes not be kept.
        await repository.DeleteBallotHistoryAsync(vote.Id, ct);

        await StoreResultAsync(vote, ct);
    }

    /// <summary>Stores the tally on the already-closed vote; also the settle path's repair.</summary>
    private async Task StoreResultAsync(AssemblyVote vote, CancellationToken ct)
    {
        var result = await ComputeResultAsync(vote, ct);
        vote.ResultJson = JsonSerializer.Serialize(result, ResultJsonOptions);

        // Closed is the state this write expects and the one it leaves: the tally lands on the
        // row the close already stamped, and a vote cancelled out from under it gets nothing.
        await repository.UpdateAsync(vote, AssemblyVoteStatus.Closed, ct: ct);
    }

    // General Assemblies: an agenda item is a draft vote pointing at its assembly, so the agenda
    // and the votes opened from it are the same rows.

    internal const int MaxLocationLength = 500; // governance_general_assemblies.Location

    public async Task<IReadOnlyList<GeneralAssemblyListItem>> GetAssembliesAsync(CancellationToken ct = default)
    {
        var votes = await repository.GetAllAsync(ct);
        var culture = CultureInfo.CurrentUICulture.Name;
        var turnout = await TurnoutByAssemblyAsync(votes, ct);

        return [.. (await repository.GetAssembliesAsync(ct))
            .Select(a => new GeneralAssemblyListItem(
                a.Id, a.StartsAt, a.Location, SafeInfoUrl(a.Location),
                a.Intro.Resolve(culture, CultureCatalog.DefaultCultureCode),
                a.AnnouncedAt, votes.Count(v => v.GeneralAssemblyId == a.Id),
                votes.Where(v => v.GeneralAssemblyId == a.Id).Min(v => v.OpenedAt),
                turnout.GetValueOrDefault(a.Id).Voters,
                turnout.GetValueOrDefault(a.Id).Electorate))];
    }

    /// <summary>
    /// Official voters and official electorate of each assembly: people with an official ballot
    /// on at least one opened item, out of people on any opened item's official roster. Indicative
    /// rows are left out because they never count toward a result. An erased member's roster row
    /// has no user id left, so it counts on its own.
    /// </summary>
    private async Task<Dictionary<Guid, (int Voters, int Electorate)>> TurnoutByAssemblyAsync(
        IReadOnlyList<AssemblyVote> votes, CancellationToken ct)
    {
        var voters = new Dictionary<Guid, HashSet<Guid>>();
        var electorate = new Dictionary<Guid, HashSet<Guid>>();
        foreach (var vote in votes.Where(v => v.GeneralAssemblyId is not null && v.OpenedAt is not null))
        {
            var assemblyId = vote.GeneralAssemblyId!.Value;
            var ballotRosters = (await repository.GetBallotsAsync(vote.Id, ct)).Select(b => b.RosterId).ToHashSet();
            var people = voters.TryGetValue(assemblyId, out var cast) ? cast : voters[assemblyId] = [];
            var entitled = electorate.TryGetValue(assemblyId, out var all) ? all : electorate[assemblyId] = [];
            foreach (var row in (await repository.GetRosterAsync(vote.Id, ct)).Where(r => r.IsOfficial))
            {
                var person = row.UserId ?? row.Id;
                entitled.Add(person);
                if (ballotRosters.Contains(row.Id)) people.Add(person);
            }
        }

        return electorate.ToDictionary(e => e.Key, e => (voters[e.Key].Count, e.Value.Count));
    }

    public async Task<GeneralAssemblyAgenda?> GetAgendaAsync(
        Guid assemblyId, bool viewerIsBoardOrAdmin, CancellationToken ct = default)
    {
        var assembly = await FindAssemblyAsync(assemblyId, ct);
        return assembly is null ? null : await AgendaForAsync(assembly, viewerIsBoardOrAdmin, ct);
    }

    public async Task<IReadOnlyList<GeneralAssemblyAgenda>> GetUpcomingAgendasAsync(
        bool viewerIsBoardOrAdmin, CancellationToken ct = default)
    {
        var now = clock.GetCurrentInstant();
        // Members vote during the meeting, so a started assembly stays listed while any item is open.
        var voting = (await SettleAllAsync(ct))
            .Where(v => v.Status == AssemblyVoteStatus.Open && v.GeneralAssemblyId is not null)
            .Select(v => v.GeneralAssemblyId!.Value)
            .ToHashSet();
        var agendas = new List<GeneralAssemblyAgenda>();
        foreach (var assembly in (await repository.GetAssembliesAsync(ct))
            .Where(a => (a.StartsAt > now || voting.Contains(a.Id)) && (viewerIsBoardOrAdmin || a.AnnouncedAt is not null))
            .OrderBy(a => a.StartsAt))
        {
            if (await AgendaForAsync(assembly, viewerIsBoardOrAdmin, ct) is { } agenda) agendas.Add(agenda);
        }

        return agendas;
    }

    public async Task<GeneralAssemblyDraft?> GetAssemblyDraftAsync(Guid assemblyId, CancellationToken ct = default)
    {
        var assembly = await FindAssemblyAsync(assemblyId, ct);
        return assembly is null
            ? null
            : new GeneralAssemblyDraft(
                assembly.StartsAt,
                assembly.Location,
                new Dictionary<string, string>(assembly.Intro.Values, StringComparer.OrdinalIgnoreCase));
    }

    public async Task<Guid?> CreateAssemblyAsync(
        GeneralAssemblyDraft draft, Guid actorUserId, CancellationToken ct = default)
    {
        if (!IsAssemblyDraftValid(draft)) return null;

        var now = clock.GetCurrentInstant();
        var assembly = new GeneralAssembly { Id = Guid.NewGuid(), CreatedAt = now };
        ApplyAssemblyDraft(assembly, draft, now);

        await repository.AddAssemblyAsync(assembly, ct);

        await audit.LogAsync(
            GovernanceAuditActions.GeneralAssemblyCreated, GovernanceAuditSubjectTypes.GeneralAssembly, assembly.Id,
            $"Created the General Assembly of {assembly.StartsAt.ToIso8601()} at {assembly.Location}.", actorUserId);
        return assembly.Id;
    }

    public async Task<AssemblyVoteActionResult> UpdateAssemblyAsync(
        Guid assemblyId, GeneralAssemblyDraft draft, Guid actorUserId, CancellationToken ct = default)
    {
        var assembly = await FindAssemblyAsync(assemblyId, ct);
        if (assembly is null) return AssemblyVoteActionResult.NotFound;
        if (!IsAssemblyDraftValid(draft)) return AssemblyVoteActionResult.Invalid;
        // Open items keep the date they opened under, so the start time is fixed from then on.
        if (draft.StartsAt != assembly.StartsAt && await VotingOpenedAsync(assemblyId, ct))
            return AssemblyVoteActionResult.WrongState;

        ApplyAssemblyDraft(assembly, draft, clock.GetCurrentInstant());
        if (!await repository.UpdateAssemblyAsync(assembly, AssemblyDateOf(assembly), ItemClosesAt(assembly), ct))
            return AssemblyVoteActionResult.NotFound;

        await audit.LogAsync(
            GovernanceAuditActions.GeneralAssemblyEdited, GovernanceAuditSubjectTypes.GeneralAssembly, assembly.Id,
            $"Edited the General Assembly of {assembly.StartsAt.ToIso8601()} at {assembly.Location}.", actorUserId);
        return AssemblyVoteActionResult.Ok;
    }

    public async Task<AssemblyVoteActionResult> DeleteAssemblyAsync(
        Guid assemblyId, Guid actorUserId, CancellationToken ct = default)
    {
        var assembly = await FindAssemblyAsync(assemblyId, ct);
        if (assembly is null) return AssemblyVoteActionResult.NotFound;

        // Refused while any vote still sits on the agenda: those are the items, not copies of them.
        if (!await repository.DeleteAssemblyAsync(assemblyId, ct)) return AssemblyVoteActionResult.WrongState;

        await audit.LogAsync(
            GovernanceAuditActions.GeneralAssemblyDeleted, GovernanceAuditSubjectTypes.GeneralAssembly, assemblyId,
            $"Deleted the General Assembly of {assembly.StartsAt.ToIso8601()} at {assembly.Location}.", actorUserId);
        return AssemblyVoteActionResult.Ok;
    }

    public async Task<int> PreFillAssemblyTranslationsAsync(
        Guid assemblyId, IReadOnlyList<string> targetCultures, Guid actorUserId, CancellationToken ct = default)
    {
        var assembly = await FindAssemblyAsync(assemblyId, ct);
        if (assembly is null) return 0;

        var intro = new Dictionary<string, string>(assembly.Intro.Values, StringComparer.OrdinalIgnoreCase);
        var source = new[] { CultureCatalog.DefaultCultureCode }
            .Concat(CultureCatalog.SupportedCultureCodes)
            .FirstOrDefault(c => HasText(intro, c));
        if (source is null) return 0;

        var filled = 0;
        foreach (var target in targetCultures.Where(t => !HasText(intro, t)))
        {
            // Blanks only: the Board's own wording in any culture outranks a machine's.
            var translated = await translation.TranslateAsync([intro[source]], source, target, ct);
            intro[target] = translated[0];
            filled++;
        }

        if (filled == 0) return 0;

        assembly.Intro = new GovernanceLocalizedText(intro);
        assembly.UpdatedAt = clock.GetCurrentInstant();
        if (!await repository.UpdateAssemblyAsync(assembly, AssemblyDateOf(assembly), ItemClosesAt(assembly), ct)) return 0;

        logger.LogInformation(
            "General assembly {AssemblyId}: pre-filled {Count} missing intro translations from {Source} for {ActorUserId}",
            assembly.Id, filled, source, actorUserId);
        return filled;

        static bool HasText(Dictionary<string, string> values, string culture) =>
            values.TryGetValue(culture, out var v) && !string.IsNullOrWhiteSpace(v);
    }

    public async Task<(AssemblyVoteActionResult Result, int Recipients)> AnnounceAsync(
        Guid assemblyId, IndicativeAudience audience, Guid actorUserId, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(audience)) return (AssemblyVoteActionResult.Invalid, 0);

        var assembly = await FindAssemblyAsync(assemblyId, ct);
        if (assembly is null) return (AssemblyVoteActionResult.NotFound, 0);
        // The voting-opened email has replaced the announcement by then.
        if (await VotingOpenedAsync(assemblyId, ct)) return (AssemblyVoteActionResult.WrongState, 0);

        // Stamped before the mail goes out, so the agenda link in it already opens for members.
        if (assembly.AnnouncedAt is null)
        {
            assembly.AnnouncedAt = clock.GetCurrentInstant();
            if (!await repository.UpdateAssemblyAsync(assembly, AssemblyDateOf(assembly), ItemClosesAt(assembly), ct))
                return (AssemblyVoteActionResult.NotFound, 0);
        }

        var items = AgendaVotes(await repository.GetAllAsync(ct), assembly.Id);

        // The same electorate an opened vote would freeze, from a transient vote that carries only
        // the audience: nothing is persisted.
        var roster = await BuildRosterAsync(new AssemblyVote { Id = assembly.Id, IndicativeAudience = audience }, ct);

        var recipients = 0;
        foreach (var (_, _, info, address, language) in await RecipientsAsync(roster, ct))
        {
            try
            {
                var message = Announcement(assembly, items, info, address, language);

                // Not the request's token: AnnouncedAt is already committed, and a closed tab must
                // not leave half the association uninformed.
                await email.SendAsync(WithContentDeliveryId(message, assembly.Id, info.Id), CancellationToken.None);
                recipients++;
            }
            catch (Exception ex)
            {
                logger.LogError(ex,
                    "Failed to send the General Assembly announcement {AssemblyId} to user {UserId}.",
                    assembly.Id, info.Id);
            }
        }

        await audit.LogAsync(
            GovernanceAuditActions.GeneralAssemblyAnnounced, GovernanceAuditSubjectTypes.GeneralAssembly, assembly.Id,
            $"Announced the General Assembly of {assembly.StartsAt.ToIso8601()} to {AudienceName(audience)}: "
            + $"{recipients} recipient(s), {items.Count} agenda item(s). Recipients already sent this exact text are not mailed again.",
            actorUserId);

        return (AssemblyVoteActionResult.Ok, recipients);
    }

    public async Task<EmailMessage?> GetAnnouncementAsync(Guid assemblyId, Guid userId, CancellationToken ct = default)
    {
        var assembly = await FindAssemblyAsync(assemblyId, ct);
        if (assembly is null
            || !(await users.GetUserInfosAsync([userId], ct)).TryGetValue(userId, out var info)
            || info.IsTombstone || string.IsNullOrWhiteSpace(info.Email)) return null;

        var language = info.PreferredLanguage.IsSupportedCultureCode()
            ? info.PreferredLanguage : CultureCatalog.DefaultCultureCode;
        return Announcement(assembly, AgendaVotes(await repository.GetAllAsync(ct), assembly.Id), info, info.Email, language);
    }

    public async Task<string?> MailAnnouncementToAsync(Guid assemblyId, Guid userId, CancellationToken ct = default)
    {
        // No content delivery id: a trial copy must not count as this member's announcement.
        if (await GetAnnouncementAsync(assemblyId, userId, ct) is not { } message) return null;
        await email.SendAsync(message, ct);
        return message.RecipientEmail;
    }

    public async Task<EmailMessage?> GetVotingOpenedAsync(Guid assemblyId, Guid userId, CancellationToken ct = default)
    {
        var assembly = await FindAssemblyAsync(assemblyId, ct);
        if (assembly is null
            || !(await users.GetUserInfosAsync([userId], ct)).TryGetValue(userId, out var info)
            || info.IsTombstone || string.IsNullOrWhiteSpace(info.Email)) return null;

        var language = info.PreferredLanguage.IsSupportedCultureCode()
            ? info.PreferredLanguage : CultureCatalog.DefaultCultureCode;
        var items = AgendaVotes(await repository.GetAllAsync(ct), assembly.Id)
            .Where(v => v.Status is AssemblyVoteStatus.Draft or AssemblyVoteStatus.Open)
            .Select(v => (EmailTitle(v, language), (IReadOnlyList<string>)
                [.. v.Options.OrderBy(o => o.Order).Select(o => o.Label.Resolve(language, v.OfficialCulture))]))
            .ToList();
        return messages.GeneralAssemblyVotingOpened(
            info.Id, info.Email, info.BurnerName, assembly.StartsAt.InZone(orgTimeZone.Zone).LocalDateTime,
            items, true, AgendaUrl(assembly.Id), language);
    }

    public async Task<string?> MailVotingOpenedToAsync(Guid assemblyId, Guid userId, CancellationToken ct = default)
    {
        // No content delivery id: a trial copy must not count as this member's voting-opened email.
        if (await GetVotingOpenedAsync(assemblyId, userId, ct) is not { } message) return null;
        await email.SendAsync(message, ct);
        return message.RecipientEmail;
    }

    private EmailMessage Announcement(
        GeneralAssembly assembly, IReadOnlyList<AssemblyVote> items, UserInfo info, string address, string language) =>
        messages.GeneralAssemblyAnnounced(
            info.Id,
            address,
            info.BurnerName,
            assembly.StartsAt.InZone(orgTimeZone.Zone).LocalDateTime,
            assembly.Location,
            assembly.Intro.Resolve(language, CultureCatalog.DefaultCultureCode),
            [.. items.Select(v => (EmailTitle(v, language), v.Kind, v.RequiredMajority))],
            AgendaUrl(assembly.Id),
            language);

    public async Task<(AssemblyVoteActionResult Result, string? RefusedItem, string? EarlierItem, int Opened)> OpenAgendaAsync(
        Guid assemblyId, bool mailBoardOnly, Guid adminUserId, CancellationToken ct = default)
    {
        var assembly = await FindAssemblyAsync(assemblyId, ct);
        if (assembly is null) return (AssemblyVoteActionResult.NotFound, null, null, 0);
        if (assembly.AnnouncedAt is null)
        {
            // A Board-only opening of an unpublished agenda would open votes members cannot find.
            if (mailBoardOnly) return (AssemblyVoteActionResult.NotAnnounced, null, null, 0);

            // Announce and open in one email, for an assembly convened outside Humans: the
            // voting-opened email links the agenda, so it is published before anything opens.
            assembly.AnnouncedAt = clock.GetCurrentInstant();
            if (!await repository.UpdateAssemblyAsync(assembly, AssemblyDateOf(assembly), ItemClosesAt(assembly), ct))
                return (AssemblyVoteActionResult.NotFound, null, null, 0);
            await audit.LogAsync(
                GovernanceAuditActions.GeneralAssemblyAnnounced, GovernanceAuditSubjectTypes.GeneralAssembly, assembly.Id,
                $"Published the General Assembly of {assembly.StartsAt.ToIso8601()} by opening its voting; "
                + "no separate announcement email was sent.",
                adminUserId);
        }

        var opened = new List<Guid>();
        try
        {
            foreach (var item in AgendaVotes(await repository.GetAllAsync(ct), assemblyId)
                         .Where(v => v.Status == AssemblyVoteStatus.Draft))
            {
                var (result, earlier) = await OpenAsync(item.Id, adminUserId, ct);
                if (result != AssemblyVoteActionResult.Ok)
                    return (result, Resolve(item.Title, item.OfficialCulture), earlier, opened.Count);
                opened.Add(item.Id);
            }

            return (AssemblyVoteActionResult.Ok, null, null, opened.Count);
        }
        finally
        {
            // Whatever stopped the loop, the items before it are open and their electorate is owed the email.
            if (opened.Count > 0) await MailVotingOpenedAsync(assembly, opened, mailBoardOnly, adminUserId);
        }
    }

    public async Task<(AssemblyVoteActionResult Result, int Recipients)> MailAgendaOpenedAsync(
        Guid assemblyId, Guid adminUserId, CancellationToken ct = default)
    {
        var assembly = await FindAssemblyAsync(assemblyId, ct);
        if (assembly is null) return (AssemblyVoteActionResult.NotFound, 0);

        var open = AgendaVotes(await repository.GetAllAsync(ct), assemblyId)
            .Where(v => v.Status == AssemblyVoteStatus.Open)
            .Select(v => v.Id)
            .ToList();
        return open.Count == 0
            ? (AssemblyVoteActionResult.WrongState, 0)
            : (AssemblyVoteActionResult.Ok, await MailVotingOpenedAsync(assembly, open, boardOnly: false, adminUserId));
    }

    public async Task<(AssemblyVoteActionResult Result, int Stopped)> StopAgendaAsync(
        Guid assemblyId, Guid adminUserId, CancellationToken ct = default)
    {
        if (await FindAssemblyAsync(assemblyId, ct) is null) return (AssemblyVoteActionResult.NotFound, 0);

        var stopped = 0;
        foreach (var item in AgendaVotes(await repository.GetAllAsync(ct), assemblyId)
                     .Where(v => v.Status == AssemblyVoteStatus.Open))
        {
            // Not the request's token: a closed tab must not leave half the agenda taking ballots.
            if (await StopAsync(item.Id, adminUserId, CancellationToken.None) == AssemblyVoteActionResult.Ok)
                stopped++;
        }

        return (AssemblyVoteActionResult.Ok, stopped);
    }

    /// <summary>
    /// One email per human for the given open items: the ones they are on the roster of, each
    /// election with its candidates, and when voting ends. Keyed on the rendered text like the
    /// announcement, so a repeated send of the same items mails nobody twice. Board only mails the
    /// roster's Board members, so they can try the vote before everyone hears of it.
    /// </summary>
    private async Task<int> MailVotingOpenedAsync(
        GeneralAssembly assembly, IReadOnlyList<Guid> openedIds, bool boardOnly, Guid actorUserId)
    {
        // Not the request's token: the votes are already open.
        var ct = CancellationToken.None;
        var votes = new List<AssemblyVote>();
        var roster = new List<AssemblyVoteRoster>();
        foreach (var id in openedIds)
        {
            if (await repository.GetByIdAsync(id, ct) is not { } vote) continue;
            votes.Add(vote);
            roster.AddRange((await repository.GetRosterAsync(id, ct)).Where(r => !boardOnly || r.IsBoardMember));
        }

        var startsAt = assembly.StartsAt.InZone(orgTimeZone.Zone).LocalDateTime;
        var recipients = 0;
        foreach (var (rosterRow, rows, info, address, language) in await RecipientsAsync(roster, ct))
        {
            try
            {
                var items = votes
                    .Where(v => rows.Any(r => r.VoteId == v.Id))
                    .Select(v => (EmailTitle(v, language), (IReadOnlyList<string>)
                        [.. v.Options.OrderBy(o => o.Order).Select(o => o.Label.Resolve(language, v.OfficialCulture))]))
                    .ToList();
                var message = messages.GeneralAssemblyVotingOpened(
                    info.Id, address, info.BurnerName, startsAt, items, rosterRow.IsOfficial, AgendaUrl(assembly.Id), language);
                await email.SendAsync(WithContentDeliveryId(message, assembly.Id, info.Id), ct);
                // The assembly reminder reads this stamp: only members told voting is open are reminded.
                await repository.StampNotifiedAsync([.. rows.Select(r => r.Id)], clock.GetCurrentInstant(), ct);
                recipients++;
            }
            catch (Exception ex)
            {
                logger.LogError(ex,
                    "Failed to send the voting-opened email for General Assembly {AssemblyId} to user {UserId}.",
                    assembly.Id, info.Id);
            }
        }

        await audit.LogAsync(
            GovernanceAuditActions.GeneralAssemblyVotingOpened, GovernanceAuditSubjectTypes.GeneralAssembly, assembly.Id,
            $"Emailed {recipients} {(boardOnly ? "Board member(s) only" : "member(s)")} that voting is open on {votes.Count} "
            + $"item(s) of the General Assembly of {assembly.StartsAt.ToIso8601()}. "
            + "Recipients already sent this exact text are not mailed again.",
            actorUserId);
        return recipients;
    }

    /// <summary>True once any item of the assembly has opened: from then its agenda and start time are fixed.</summary>
    private async Task<bool> VotingOpenedAsync(Guid? assemblyId, CancellationToken ct) =>
        assemblyId is { } id
        && (await repository.GetAllAsync(ct)).Any(v => v.GeneralAssemblyId == id && v.OpenedAt is not null);

    private async Task<GeneralAssembly?> FindAssemblyAsync(Guid assemblyId, CancellationToken ct) =>
        (await repository.GetAssembliesAsync(ct)).FirstOrDefault(a => a.Id == assemblyId);

    /// <summary>
    /// Members may challenge an assembly decision in court for 40 days (LO 1/2002, Art. 40.3), so ballots stay
    /// checkable that long; one more day to be safe (Peter, 2026-12-20).
    /// </summary>
    private static readonly Duration ShredWait = Duration.FromDays(41);

    public async Task<BallotShred?> GetBallotShredAsync(Guid assemblyId, CancellationToken ct = default)
    {
        if (await FindAssemblyAsync(assemblyId, ct) is null) return null;

        var items = AgendaVotes(await SettleAllAsync(ct), assemblyId);
        var ballots = 0;
        foreach (var item in items.Where(v => v.Status is AssemblyVoteStatus.Closed or AssemblyVoteStatus.Cancelled))
        {
            ballots += (await repository.GetBallotsAsync(item.Id, ct)).Count(b => b.Choice is not null);
        }

        var unlocksAt = ShredUnlocksAt(items);
        return new BallotShred(ballots, unlocksAt, clock.GetCurrentInstant() >= unlocksAt);
    }

    public async Task<(AssemblyVoteActionResult Result, int Shredded)> ShredBallotsAsync(
        Guid assemblyId, CancellationToken ct = default)
    {
        if (await FindAssemblyAsync(assemblyId, ct) is null) return (AssemblyVoteActionResult.NotFound, 0);

        var items = AgendaVotes(await SettleAllAsync(ct), assemblyId);
        if (ShredUnlocksAt(items) is not { } unlocksAt || clock.GetCurrentInstant() < unlocksAt)
            return (AssemblyVoteActionResult.WrongState, 0);
        // The stored result is the only record left afterwards, so a close still finishing its tail waits for it.
        if (items.Any(v => v.Status == AssemblyVoteStatus.Closed && v.ResultJson is null))
            return (AssemblyVoteActionResult.WrongState, 0);

        var shredded = 0;
        foreach (var item in items.Where(v => v.Status is AssemblyVoteStatus.Closed or AssemblyVoteStatus.Cancelled))
        {
            // Not the request's token: a closed tab must not leave half the agenda shredded.
            var emptied = await repository.ShredBallotsAsync(item.Id, CancellationToken.None);
            if (emptied == 0) continue;

            shredded += emptied;
            await audit.LogAsync(
                GovernanceAuditActions.AssemblyBallotsShredded, GovernanceAuditSubjectTypes.AssemblyVote, item.Id,
                $"Shredded the choices of {emptied} ballot(s) on assembly vote {item.Id}; who voted is kept.");
        }

        return (AssemblyVoteActionResult.Ok, shredded);
    }

    private static Instant? ShredUnlocksAt(IReadOnlyList<AssemblyVote> items)
    {
        if (items.Any(v => v.Status == AssemblyVoteStatus.Open)) return null;
        var lastClosedAt = items
            .Where(v => v.Status is AssemblyVoteStatus.Closed or AssemblyVoteStatus.Cancelled)
            .Max(v => v.ClosedAt);
        return lastClosedAt + ShredWait;
    }

    /// <summary>How long a closed assembly keeps its "Results are in" card before it is only in the past list.</summary>
    private static readonly Duration NewResultsFor = Duration.FromDays(14);

    public async Task<IReadOnlyList<PastAssembly>> GetPastAssembliesAsync(
        bool viewerIsBoardOrAdmin, CancellationToken ct = default)
    {
        var now = clock.GetCurrentInstant();
        var votes = await SettleAllAsync(ct);
        return [.. (await repository.GetAssembliesAsync(ct))
            .Where(a => a.StartsAt <= now && (viewerIsBoardOrAdmin || a.AnnouncedAt is not null))
            .Select(a => (Assembly: a, Items: AgendaVotes(votes, a.Id)))
            .Where(x => x.Items.TrueForAll(v => v.Status != AssemblyVoteStatus.Open))
            .Select(x => (x.Assembly, ResultsAt: x.Items.Where(v => v.Status == AssemblyVoteStatus.Closed).Max(v => v.ClosedAt)))
            .Select(x => new PastAssembly(x.Assembly.Id, x.Assembly.StartsAt, x.ResultsAt, x.ResultsAt >= now - NewResultsFor))
            .OrderByDescending(p => p.StartsAt)];
    }

    public async Task<AssemblyResults?> GetAssemblyResultsAsync(
        Guid assemblyId, bool viewerIsBoardOrAdmin, CancellationToken ct = default)
    {
        if (await GetAgendaAsync(assemblyId, viewerIsBoardOrAdmin, ct) is not { } agenda) return null;

        var results = new Dictionary<Guid, AssemblyVoteResultsView>();
        foreach (var item in agenda.Items.Where(i => i.Status == AssemblyVoteStatus.Closed))
        {
            if (await GetResultsAsync(item.VoteId, ct) is { } result) results[item.VoteId] = result;
        }

        return new AssemblyResults(agenda, results);
    }

    private async Task<GeneralAssemblyAgenda?> AgendaForAsync(
        GeneralAssembly assembly, bool viewerIsBoardOrAdmin, CancellationToken ct)
    {
        // Until the announcement the agenda is the Board's working draft.
        if (assembly.AnnouncedAt is null && !viewerIsBoardOrAdmin) return null;

        var culture = CultureInfo.CurrentUICulture.Name;
        var votes = AgendaVotes(await SettleAllAsync(ct), assembly.Id);
        var items = votes
            .Select(v => new GeneralAssemblyAgendaItem(
                v.Id,
                v.AgendaOrder,
                Resolve(v.Title, v.OfficialCulture),
                Resolve(v.OfficialText, v.OfficialCulture),
                v.OfficialCulture,
                IsTranslation: v.OfficialText.HasCulture(culture)
                               && !culture.Equals(v.OfficialCulture, StringComparison.OrdinalIgnoreCase),
                v.Kind,
                v.RequiredMajority,
                SafeInfoUrl(v.InfoUrl),
                v.Status,
                [.. v.Options.OrderBy(o => o.Order)
                    .Select(o => new AssemblyVoteOptionView(
                        o.Key, Resolve(o.Label, v.OfficialCulture), o.Order, o.UserId, SafeInfoUrl(o.Url)))],
                v.Seats))
            .ToList();

        return new GeneralAssemblyAgenda(
            assembly.Id,
            assembly.StartsAt,
            assembly.Location,
            SafeInfoUrl(assembly.Location),
            assembly.Intro.Resolve(culture, CultureCatalog.DefaultCultureCode),
            assembly.AnnouncedAt,
            items,
            votes.Min(v => v.OpenedAt));
    }

    private static List<AssemblyVote> AgendaVotes(IEnumerable<AssemblyVote> votes, Guid assemblyId) =>
        [.. votes
            .Where(v => v.GeneralAssemblyId == assemblyId)
            .OrderBy(v => v.AgendaOrder ?? int.MaxValue)
            .ThenBy(v => v.CreatedAt)];

    /// <summary>
    /// The draft as saved: an agenda item takes its acta date and its closing time from its
    /// assembly, whatever was typed. <c>Found</c> is false when the draft names an assembly that
    /// does not exist.
    /// </summary>
    private async Task<(bool Found, AssemblyVoteDraft Draft)> ResolveAssemblyAsync(
        AssemblyVoteDraft draft, CancellationToken ct)
    {
        if (draft.GeneralAssemblyId is not { } assemblyId) return (true, draft);

        var assembly = await FindAssemblyAsync(assemblyId, ct);
        return assembly is null
            ? (false, draft)
            : (true, draft with { AssemblyDate = AssemblyDateOf(assembly), ClosesAt = ItemClosesAt(assembly) });
    }

    private LocalDate AssemblyDateOf(GeneralAssembly assembly) =>
        assembly.StartsAt.InZone(orgTimeZone.Zone).Date;

    /// <summary>
    /// How long after its assembly starts an agenda item closes by itself. The Board stops the
    /// assembly's voting during the meeting; this only ends a vote nobody stopped, and is never
    /// shown or mailed as a deadline.
    /// </summary>
    internal static readonly Duration AgendaItemBackstop = Duration.FromDays(7);

    private static Instant ItemClosesAt(GeneralAssembly assembly) => assembly.StartsAt + AgendaItemBackstop;

    private static bool IsAssemblyDraftValid(GeneralAssemblyDraft draft) =>
        !string.IsNullOrWhiteSpace(draft.Location)
        && Fits(draft.Location.Trim(), MaxLocationLength)
        && draft.Intro.Keys.All(c => Fits(c, MaxCultureLength));

    private static void ApplyAssemblyDraft(GeneralAssembly assembly, GeneralAssemblyDraft draft, Instant now)
    {
        assembly.StartsAt = draft.StartsAt;
        assembly.Location = draft.Location.Trim();
        assembly.Intro = new GovernanceLocalizedText(
            draft.Intro
                .Where(kv => !string.IsNullOrWhiteSpace(kv.Value))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase));
        assembly.UpdatedAt = now;
    }

    /// <summary>
    /// Keyed on the rendered text: pressing Announce again re-sends only to members who did not
    /// get this exact email, and a corrected agenda reaches everybody.
    /// </summary>
    private static EmailMessage WithContentDeliveryId(EmailMessage message, Guid assemblyId, Guid userId)
    {
        var key = string.Create(CultureInfo.InvariantCulture,
            $"{message.TemplateName}:{assemblyId:N}:{userId:N}:{message.Subject}\n{message.HtmlBody}");
        return message with
        {
            DeliveryId = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16)),
        };
    }

    private static string AudienceName(IndicativeAudience audience) => audience switch
    {
        IndicativeAudience.Colaboradores => "Asociados, Board and Colaboradores",
        IndicativeAudience.AllMembers => "all members",
        _ => "Asociados and Board",
    };

    private static string AgendaUrl(Guid assemblyId) => $"/Governance/Assembly/{assemblyId}";

    private static string VoteFlowUrl(Guid assemblyId) => $"/Governance/Assembly/{assemblyId}/Vote";
}
