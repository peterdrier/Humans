using Humans.Base.Interfaces;
using NodaTime;

namespace Humans.Didit.Contracts;

/// <summary>
/// Didit's hosted ID check (document and selfie). The caller sends the person to <see cref="DiditSession.Url"/> and,
/// when they come back, reads the decision server to server; the return URL's own parameters are never trusted.
/// Nothing is stored here. Dependency failures propagate.
/// </summary>
public interface IDiditService : IApplicationService
{
    Task<DiditSession> StartAsync(DiditSessionRequest request, CancellationToken ct = default);

    /// <summary>Null when Didit knows no session with this id.</summary>
    Task<DiditDecision?> GetDecisionAsync(string sessionId, CancellationToken ct = default);
}

/// <summary>Didit compares the document's name with the expected one and flags a mismatch itself.</summary>
public sealed record DiditSessionRequest(
    Guid UserId, string ExpectedFirstName, string ExpectedLastName, Uri ReturnUrl, string Language);

public sealed record DiditSession(string SessionId, Uri Url);

/// <summary>
/// What Didit decided. <c>UserId</c> is the person the session was started for, null when the session is not one of
/// ours. <c>BirthDate</c> is personal data: hold it for the request only, never store or log it.
/// </summary>
public sealed record DiditDecision(
    string SessionId, Guid? UserId, DiditStatus Status, LocalDate? BirthDate, bool NameMismatch);

public enum DiditStatus
{
    /// <summary>Not finished yet, or waiting on Didit's manual review.</summary>
    Pending,
    Approved,
    /// <summary>Declined, abandoned or expired.</summary>
    Declined,
}
