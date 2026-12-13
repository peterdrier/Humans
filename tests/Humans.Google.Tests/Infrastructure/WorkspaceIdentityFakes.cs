using Humans.Audit.Contracts;
using Humans.Google.Contracts;
using Humans.Google.Data;
using Humans.Google.Domain;
using Humans.Google.Services;
using Humans.Users.Contracts;
using NodaTime;
using NodaTime.Testing;
using NSubstitute;

namespace Humans.Google.Tests.Infrastructure;

/// <summary>Resolves identity reads through the real service while keeping sync writes recordable.</summary>
internal static class WorkspaceIdentityFakes
{
    public static IWorkspaceIdentityManagement ResolvingThrough(IUserService users, InMemoryWorkspaceIdentityRepository? repo = null)
    {
        var real = Create(users, repo ?? new InMemoryWorkspaceIdentityRepository());
        var fake = Substitute.For<IWorkspaceIdentityManagement>();
        fake.GetWorkspaceIdentityAsync(default)
            .ReturnsForAnyArgs(ci => real.GetWorkspaceIdentityAsync(ci.Arg<Guid>(), ci.Arg<CancellationToken>()));
        fake.GetWorkspaceIdentitiesAsync(default!)
            .ReturnsForAnyArgs(ci => real.GetWorkspaceIdentitiesAsync(
                ci.Arg<IReadOnlyCollection<Guid>>(), ci.Arg<CancellationToken>()));
        fake.GetDriveEmailsAsync()
            .ReturnsForAnyArgs(ci => real.GetDriveEmailsAsync(ci.Arg<CancellationToken>()));
        return fake;
    }

    public static WorkspaceIdentityService Create(
        IUserService users,
        IWorkspaceIdentityRepository repo,
        IAuditLogService? audit = null,
        IClock? clock = null) =>
        new(repo, users, audit ?? Substitute.For<IAuditLogService>(),
            clock ?? new FakeClock(Instant.FromUtc(2026, 10, 21, 12, 0)),
            TestGoogleCaller.Create(new FakeCurrentUserContext()));
}

/// <summary>Dictionary-backed <see cref="IWorkspaceIdentityRepository"/>.</summary>
internal sealed class InMemoryWorkspaceIdentityRepository : IWorkspaceIdentityRepository
{
    public Dictionary<Guid, WorkspaceIdentityRecord> Rows { get; } = [];

    public Task<WorkspaceIdentityRecord?> GetAsync(Guid userId, CancellationToken ct = default) =>
        Task.FromResult(Rows.TryGetValue(userId, out var row) ? Copy(row) : null);

    public Task<IReadOnlyList<WorkspaceIdentityRecord>> GetAllAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<WorkspaceIdentityRecord>>(Rows.Values.Select(Copy).ToList());

    public Task UpsertAsync(Guid userId, string? email, GoogleEmailStatus status, Instant now, CancellationToken ct = default)
    {
        var driveEmail = Rows.TryGetValue(userId, out var row) && string.Equals(row.Email, email, StringComparison.OrdinalIgnoreCase)
            ? row.DriveEmail
            : null;
        Rows[userId] = new WorkspaceIdentityRecord
        {
            UserId = userId,
            Email = email,
            Status = status,
            DriveEmail = driveEmail,
            UpdatedAt = now
        };
        return Task.CompletedTask;
    }

    public Task SetDriveEmailAsync(
        Guid userId, string email, GoogleEmailStatus status, string driveEmail, Instant now, CancellationToken ct = default)
    {
        Rows[userId] = new WorkspaceIdentityRecord
        {
            UserId = userId,
            Email = email,
            Status = status,
            DriveEmail = driveEmail,
            UpdatedAt = now
        };
        return Task.CompletedTask;
    }

    public Task<bool> DeleteAsync(Guid userId, CancellationToken ct = default) => Task.FromResult(Rows.Remove(userId));

    private static WorkspaceIdentityRecord Copy(WorkspaceIdentityRecord r) =>
        new() { UserId = r.UserId, Email = r.Email, Status = r.Status, DriveEmail = r.DriveEmail, UpdatedAt = r.UpdatedAt };
}
