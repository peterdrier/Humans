using Humans.Rideshare.Domain;
using Humans.Rideshare.Services;
using NodaTime;

namespace Humans.Rideshare.Models;

internal sealed record BoardViewModel(
    string EventName,
    LocalDate Date,
    RideshareDirection Direction,
    RideshareSettingsData? Settings,
    Guid CurrentUserId,
    IReadOnlyList<TripView> Trips,
    IReadOnlyList<RequestView> Requests,
    IReadOnlyList<TripView> MyActiveOffers)
{
    public bool HasSettings => Settings is not null;

    public static BoardViewModel Build(RideshareSnapshot snapshot, LocalDate date, RideshareDirection direction, Guid currentUserId)
    {
        var joinableTrips = snapshot.JoinableTrips(date, direction);
        var mine = joinableTrips
            .Where(t => t.UserId == currentUserId)
            .OrderBy(t => t.DepartureDate).ThenBy(t => t.CreatedAt)
            .ToList();

        return new BoardViewModel(
            snapshot.EventName,
            date,
            direction,
            snapshot.Settings,
            currentUserId,
            joinableTrips
                .OrderBy(t => t.DepartureDate).ThenBy(t => t.MemberPlaceLabel, StringComparer.CurrentCultureIgnoreCase).ThenBy(t => t.CreatedAt).ToList(),
            snapshot.ActiveRequests(date, direction)
                .OrderBy(r => r.PickupPlaceLabel, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.CreatedAt).ToList(),
            mine);
    }

    /// <summary>Default board date: the direction's window start when the event is set up, else today.</summary>
    public static LocalDate DefaultDate(RideshareSettingsData? settings, RideshareDirection direction, LocalDate today) =>
        settings is null ? today
        : direction == RideshareDirection.Inbound ? settings.InboundWindowStart
        : settings.OutboundWindowStart;
}
