using System.Collections.Concurrent;
using Humans.Didit.Contracts;
using NodaTime;

namespace Humans.Didit.Services;

/// <summary>
/// Stands in for Didit on a non-production host without its keys. A session sends the person to
/// <c>/Didit/Fake/{id}</c>, where the tester plays the document Didit would read. Sessions live in memory only.
/// </summary>
internal sealed class FakeDiditService : IDiditService
{
    private readonly ConcurrentDictionary<string, FakeSession> _sessions = new(StringComparer.Ordinal);

    public Task<DiditSession> StartAsync(DiditSessionRequest request, CancellationToken ct = default)
    {
        var id = Guid.NewGuid().ToString("D");
        _sessions[id] = new FakeSession(request, null);
        return Task.FromResult(new DiditSession(id, new Uri($"/Didit/Fake/{id}", UriKind.Relative)));
    }

    public Task<DiditDecision?> GetDecisionAsync(string sessionId, CancellationToken ct = default) =>
        Task.FromResult(_sessions.TryGetValue(sessionId, out var session)
            ? session.Decision ?? new DiditDecision(sessionId, session.Request.UserId, DiditStatus.Pending, null, false)
            : null);

    internal DiditSessionRequest? Find(string sessionId) =>
        _sessions.TryGetValue(sessionId, out var session) ? session.Request : null;

    /// <summary>Records what the fake document said and returns where Didit would send the person back to.</summary>
    internal Uri? Complete(string sessionId, DiditStatus status, LocalDate? birthDate, bool nameMismatch)
    {
        if (!_sessions.TryGetValue(sessionId, out var session)) return null;
        _sessions[sessionId] = session with
        {
            Decision = new DiditDecision(sessionId, session.Request.UserId, status, birthDate, nameMismatch),
        };
        var back = session.Request.ReturnUrl.AbsoluteUri;
        var separator = back.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        return new Uri($"{back}{separator}verificationSessionId={sessionId}&status={status}");
    }

    private sealed record FakeSession(DiditSessionRequest Request, DiditDecision? Decision);
}
