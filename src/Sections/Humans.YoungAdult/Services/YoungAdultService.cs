using Humans.Base.Interfaces;
using Humans.Didit.Contracts;
using Humans.Grants.Contracts;
using Humans.Settings.Contracts;
using Humans.Users.Contracts;
using NodaTime;

namespace Humans.YoungAdult.Services;

/// <summary>
/// Decides who gets the young-adult grant from Didit's reading of their ID. The birth date lives only in this request:
/// it is never stored, logged or passed on. Didit matches the document's name against the account's legal name.
/// </summary>
internal sealed class YoungAdultService(
    IDiditService didit,
    IGrantService grantReads,
    IGrantWrite grants,
    ISettingsService settings,
    IUserService users,
    IOrgTimeZone orgTimeZone,
    IClock clock,
    ILogger<YoungAdultService> logger) : IApplicationService
{
    /// <summary>The open program with the young-adult source key, and its event's first day.</summary>
    private sealed record OpenProgram(Guid Id, LocalDate EventFirstDay);

    /// <summary>True when an open program exists and the person holds no live grant under it.</summary>
    public async Task<bool> OffersCheckAsync(Guid userId, CancellationToken ct = default) =>
        await OpenProgramAsync(ct) is { } program && !await HoldsAsync(userId, program, ct);

    /// <summary>True when an open young-adult program for an event exists.</summary>
    internal async Task<bool> IsOnOfferAsync(CancellationToken ct = default) => await OpenProgramAsync(ct) is not null;

    /// <summary>Where to send the person; null when the check is not on offer to them.</summary>
    public async Task<Uri?> StartAsync(Guid userId, Uri returnUrl, string language, CancellationToken ct = default)
    {
        if (!await OffersCheckAsync(userId, ct)) return null;
        var user = await users.GetUserInfoAsync(userId, ct)
            ?? throw new InvalidOperationException($"User {userId} not found.");
        var session = await didit.StartAsync(
            new DiditSessionRequest(userId, user.FirstName, user.LastName, returnUrl, language), ct);
        logger.LogInformation("Under-26 check {SessionId} started for {UserId}", session.SessionId, userId);
        return session.Url;
    }

    /// <summary>Reads the session from Didit, never from the return URL, and grants on a pass.</summary>
    public async Task<YoungAdultOutcome> CompleteAsync(Guid userId, string sessionId, CancellationToken ct = default)
    {
        var decision = await didit.GetDecisionAsync(sessionId, ct);
        if (decision is null)
        {
            logger.LogWarning("Under-26 check {SessionId} for {UserId}: Didit knows no such session", sessionId, userId);
            return YoungAdultOutcome.CheckFailed;
        }
        return await DecideAsync(userId, decision, ct);
    }

    /// <summary>Also the demo story's way in, with a made-up decision.</summary>
    internal async Task<YoungAdultOutcome> DecideAsync(Guid userId, DiditDecision decision, CancellationToken ct = default)
    {
        var outcome = await JudgeAsync(userId, decision, ct);
        if (outcome == YoungAdultOutcome.Qualified)
        {
            var issued = await grants.IssueAsync(Section.SourceKey, userId, decision.SessionId, userId, ct);
            if (!issued.Succeeded)
            {
                logger.LogWarning("Under-26 check {SessionId} for {UserId} passed but Grants refused: {Refusal}",
                    decision.SessionId, userId, issued.Refusal);
                return YoungAdultOutcome.Unavailable;
            }
        }
        logger.LogInformation("Under-26 check {SessionId} for {UserId}: {Outcome}", decision.SessionId, userId, outcome);
        return outcome;
    }

    private async Task<YoungAdultOutcome> JudgeAsync(Guid userId, DiditDecision decision, CancellationToken ct)
    {
        if (decision.UserId != userId) return YoungAdultOutcome.NotYours;
        if (await OpenProgramAsync(ct) is not { } program) return YoungAdultOutcome.Unavailable;
        if (decision.NameMismatch) return YoungAdultOutcome.NameMismatch;
        return decision switch
        {
            { Status: DiditStatus.Pending } => YoungAdultOutcome.Pending,
            { Status: DiditStatus.Approved, BirthDate: { } birthDate } =>
                Judge(birthDate, program.EventFirstDay, clock.GetCurrentInstant().InZone(orgTimeZone.Zone).Date),
            _ => YoungAdultOutcome.CheckFailed,
        };
    }

    /// <summary>At least 18 on the event's first day, and under 26 today (Europe/Madrid).</summary>
    internal static YoungAdultOutcome Judge(LocalDate birthDate, LocalDate eventFirstDay, LocalDate today)
    {
        if (birthDate.PlusYears(18) > eventFirstDay) return YoungAdultOutcome.TooYoung;
        if (birthDate.PlusYears(26) <= today) return YoungAdultOutcome.TooOld;
        return YoungAdultOutcome.Qualified;
    }

    private async Task<OpenProgram?> OpenProgramAsync(CancellationToken ct)
    {
        var program = (await grantReads.GetProgramSummariesAsync(ct)).FirstOrDefault(p =>
            p.IsOpen && string.Equals(p.SourceKey, Section.SourceKey, StringComparison.Ordinal));
        if (program?.EventSettingsId is not { } eventId) return null;
        return await settings.GetEventSettingsByIdAsync(eventId, ct) is { } evt
            ? new OpenProgram(program.ProgramId, evt.GateOpeningDate)
            : null;
    }

    private async Task<bool> HoldsAsync(Guid userId, OpenProgram program, CancellationToken ct) =>
        (await grantReads.GetActiveGrantsAsync(userId, ct)).Any(g => g.ProgramId == program.Id);
}
