using Humans.Shifts.Contracts;
using Humans.Shifts.Domain;
using NodaTime;

namespace Humans.Shifts.Services;

/// <summary>One department's week in the Monday shifts summary. Signups count once per range action.</summary>
/// <param name="TeamId">The rotas' team.</param>
/// <param name="NewSignups">Made in the past week, whatever became of them.</param>
/// <param name="Bails">Bailed in the past week.</param>
/// <param name="Pending">Waiting for a coordinator now.</param>
/// <param name="OldestPendingSince">When the longest-waiting request was made; null when none waits.</param>
/// <param name="UnderMinimum">Shifts starting in the coming week with fewer confirmed than their minimum.</param>
internal sealed record DepartmentWeek(
    Guid TeamId, int NewSignups, int Bails, int Pending, Instant? OldestPendingSince, int UnderMinimum)
{
    public bool HasNews => NewSignups > 0 || Bails > 0 || Pending > 0 || UnderMinimum > 0;
}

/// <summary>Builds the Monday shifts summary from one event's rotas.</summary>
internal static class ShiftWeeklyDigest
{
    private static readonly Duration Week = Duration.FromDays(7);

    /// <summary>Departments with nothing to report are left out.</summary>
    internal static IReadOnlyList<DepartmentWeek> Summarize(IEnumerable<Rota> rotas, BurnSettingsInfo calendar, Instant now)
    {
        var since = now - Week;
        var until = now + Week;
        return [.. rotas
            .GroupBy(rota => rota.TeamId)
            .Select(team =>
            {
                var shifts = team.SelectMany(rota => rota.Shifts).ToList();
                var signups = shifts.SelectMany(shift => shift.ShiftSignups).ToList();
                var pending = signups.Where(signup => signup.Status == SignupStatus.Pending).ToList();
                return new DepartmentWeek(
                    team.Key,
                    Blocks(signups.Where(signup => signup.CreatedAt >= since)),
                    Blocks(signups.Where(signup => signup.Status == SignupStatus.Bailed && signup.ReviewedAt >= since)),
                    Blocks(pending),
                    pending.Count == 0 ? null : pending.Min(signup => signup.CreatedAt),
                    shifts.Count(shift => shift.GetAbsoluteStart(calendar) is var start && start > now && start <= until
                        && shift.ShiftSignups.Count(signup => signup.Status == SignupStatus.Confirmed) < shift.MinVolunteers));
            })
            .Where(week => week.HasNews)];
    }

    private static int Blocks(IEnumerable<ShiftSignup> signups) =>
        signups.Select(signup => signup.SignupBlockId ?? signup.Id).Distinct().Count();
}
