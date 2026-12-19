using Humans.Base.Attributes;

namespace Humans.Shifts.Contracts;

/// <summary>
/// The signup verbs other sections call: profile and onboarding sign-ups, no-show history, and the cancel that
/// account anonymisation runs.
/// </summary>
public interface IShiftSignups
{
    /// <summary>The caller signs themselves up. Auto-confirms on Public rotas.</summary>
    Task<SignupResult> SignUpAsync(Guid shiftId);

    /// <summary>The caller takes all-day shifts over a range, sharing a SignupBlockId for grouped bail.</summary>
    Task<SignupResult> SignUpRangeAsync(Guid rotaId, int startDayOffset, int endDayOffset);
}

/// <summary>
/// The verbs <c>Humans.Development</c>'s seeder adds for a realistic status spread and its reset path.
/// </summary>
internal interface IShiftSignupSeeding : IShiftSignups
{
    /// <summary>
    /// Signs <paramref name="userId"/> up. Auto-confirms on Public rotas. Pass
    /// <see cref="ShiftSignupRequestFlags.Privileged"/> only when the caller has verified an admin or coordinator.
    /// </summary>
    [InternalContract]
    Task<SignupResult> SignUpAsync(
        Guid userId,
        Guid shiftId,
        Guid? actorUserId = null,
        ShiftSignupRequestFlags flags = ShiftSignupRequestFlags.None);

    /// <summary>All-day shifts over a range for <paramref name="userId"/>, sharing a SignupBlockId for grouped bail.</summary>
    [InternalContract]
    Task<SignupResult> SignUpRangeAsync(
        Guid userId,
        Guid rotaId,
        int startDayOffset,
        int endDayOffset,
        Guid? actorUserId = null,
        ShiftSignupRequestFlags flags = ShiftSignupRequestFlags.None);

    [InternalContract]
    Task<SignupResult> VoluntellAsync(Guid userId, Guid shiftId, Guid enrollerUserId);

    /// <summary>Bails as <paramref name="actorUserId"/>, who must own the signup or approve its department.</summary>
    [InternalContract]
    Task<SignupResult> BailAsync(Guid signupId, Guid actorUserId, string? reason);

    /// <summary>For the demo story, which already decided; recorded as <paramref name="reviewerUserId"/>'s.</summary>
    [InternalContract]
    Task<SignupResult> RefuseAsync(Guid signupId, Guid reviewerUserId, string? reason);

}

[Flags]
public enum ShiftSignupRequestFlags
{
    None = 0,
    Privileged = 1,
    SkipConflicts = 2,
}

/// <summary>For a block signup <see cref="SignupId"/> is the last row created.</summary>
public record SignupResult
{
    public bool Success { get; init; }
    public string? Warning { get; init; }
    public string? Error { get; init; }
    public Guid? SignupId { get; init; }

    public static SignupResult Ok(Guid signupId, string? warning = null) =>
        new() { Success = true, SignupId = signupId, Warning = warning };

    public static SignupResult Fail(string error) =>
        new() { Success = false, Error = error };
}

public static class ShiftSignupHelper
{
    /// <summary>The single source of truth for which statuses count as active.</summary>
    public static (HashSet<Guid> ShiftIds, Dictionary<Guid, SignupStatus> Statuses) ResolveActiveStatuses(
        IReadOnlyList<ShiftSignupSummary> signups)
    {
        var active = signups.Where(s => s.IsActive).ToList();

        var shiftIds = active.Select(s => s.ShiftId).ToHashSet();
        var statuses = active.ToDictionary(s => s.ShiftId, s => s.Status);

        return (shiftIds, statuses);
    }
}
