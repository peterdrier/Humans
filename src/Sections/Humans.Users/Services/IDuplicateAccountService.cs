using Humans.Base.Interfaces;
using NodaTime;

namespace Humans.Users.Services;

/// <summary>Detection only: resolution is <see cref="IAccountMergeService.MergeAsync"/>.</summary>
internal interface IDuplicateAccountService : IApplicationService
{
    /// <summary>Overlaps across <c>User.Email</c> and every <c>UserEmail</c> row, case-insensitive, gmail/googlemail equivalent.</summary>
    Task<IReadOnlyList<DuplicateAccountGroup>> DetectDuplicatesAsync(CancellationToken ct = default);
}

internal sealed class DuplicateAccountGroup
{
    public string SharedEmail { get; init; } = string.Empty;

    public List<DuplicateAccountInfo> Accounts { get; init; } = [];
}

internal sealed class DuplicateAccountInfo
{
    public Guid UserId { get; init; }
    public string? Email { get; init; }
    public string? MembershipStatus { get; init; }
    public Instant? LastSignIn { get; init; }
    public Instant? CreatedAt { get; init; }
    public bool HasProfile { get; init; }
    public List<string> Teams { get; init; } = [];
}
