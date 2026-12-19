using Humans.Base.Interfaces;
using Humans.Gdpr.Contracts;
using NodaTime;

namespace Humans.Rideshare.Services;

/// <summary>
/// Writes act for the caller (<c>ICurrentUserContext</c>); nobody and system callers get <c>AccessDeniedException</c>.
/// Missing and forbidden targets return explicit access failures (404 / 403).
/// Expected rule refusals return resource keys for the controller to localize; dependency exceptions propagate.
/// </summary>
internal interface IRideshareService : IApplicationService
{
    /// <summary>A null or unknown event gives an empty snapshot with no settings, labelled with the current year.</summary>
    Task<RideshareSnapshot> GetSnapshotAsync(Guid? eventSettingsId, CancellationToken ct = default);

    /// <summary>
    /// Creates the offer and seeds its inverse leg. A null event refuses as not set up.
    /// </summary>
    Task<RideshareMutationResult> CreateOfferAsync(Guid? eventSettingsId, TripSave save, CancellationToken ct = default);
    Task<RideshareMutationResult> UpdateOfferAsync(Guid tripId, TripSave save, CancellationToken ct = default);
    Task<RideshareMutationResult> CancelOfferAsync(Guid tripId, CancellationToken ct = default);

    Task<RideshareMutationResult> CreateRequestAsync(Guid? eventSettingsId, RequestSave save, CancellationToken ct = default);
    Task<RideshareMutationResult> UpdateRequestAsync(Guid requestId, RequestSave save, CancellationToken ct = default);
    Task<RideshareMutationResult> CancelRequestAsync(Guid requestId, CancellationToken ct = default);

    /// <summary>
    /// Rider → offer when <paramref name="requestId"/> is null; driver answering a pin
    /// ("I can take you") when it is set — then <paramref name="seats"/> 0 means the request's party size.
    /// </summary>
    Task<RideshareMutationResult> ExpressInterestAsync(Guid tripId, Guid? requestId, int seats, string? message, CancellationToken ct = default);
    Task<RideshareMutationResult> AcceptInterestAsync(Guid interestId, CancellationToken ct = default);
    Task<RideshareMutationResult> DeclineInterestAsync(Guid interestId, CancellationToken ct = default);
    Task<RideshareMutationResult> WithdrawInterestAsync(Guid interestId, CancellationToken ct = default);

    Task<RideshareMutationResult> SaveSettingsAsync(Guid? eventSettingsId, RideshareSettingsData save, CancellationToken ct = default);

    // On the interface so the caching decorator, which carries these, reaches the inner service.
    Task<IReadOnlyList<UserDataSlice>> ContributeForUserAsync(Guid userId, CancellationToken ct);
    Task EraseForUserAsync(Guid userId, CancellationToken ct);
    Task ReassignAsync(Guid mergedFromUserId, Guid mergedToUserId, Guid actorUserId, Instant now, CancellationToken ct);
}

/// <summary>A mutation success, access failure, or untranslated rule refusal.</summary>
internal sealed record RideshareMutationResult(
    RideshareRefusal? Refusal = null, RideshareAccessFailure? AccessFailure = null);

internal enum RideshareAccessFailure
{
    NotFound,
    Forbidden,
}

/// <summary>Expected input or state failure, localized only by the caller.</summary>
internal sealed record RideshareRefusal(string Key, params object[] Args);
