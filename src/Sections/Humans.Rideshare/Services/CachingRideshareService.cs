using Humans.Base.Caching;
using Humans.Base.Interfaces.Caching;
using Humans.Gdpr.Contracts;
using Humans.Settings.Contracts;
using Humans.Users.Contracts;
using Microsoft.Extensions.DependencyInjection;
using NodaTime;

namespace Humans.Rideshare.Services;

/// <summary>
/// One <see cref="RideshareSnapshot"/> per event; every write clears the whole cache (an event rebuilds in
/// milliseconds). Carries <see cref="IUserDataContributor"/> and <see cref="IUserMerge"/> because erasure and the
/// merge fold change cached rows.
/// </summary>
internal sealed class CachingRideshareService(
    IServiceScopeFactory scopeFactory,
    ILogger<CachingRideshareService> logger)
    : TrackedCache<Guid, RideshareSnapshot>("Rideshare.Snapshot", warmOnStartup: false, logger),
      IRideshareService, IUserDataContributor, IUserMerge, IEventSettingsChangeListener
{
    public const string InnerServiceKey = "rideshare-inner";

    public ICacheStats SnapshotCacheStats => this;

    public async Task<RideshareSnapshot> GetSnapshotAsync(Guid? eventSettingsId, CancellationToken ct = default) =>
        eventSettingsId is { } id
            ? (await GetAsync(id, ct))!
            : await WithInnerAsync(inner => inner.GetSnapshotAsync(null, ct));

    protected override async ValueTask<RideshareSnapshot?> LoadRowAsync(Guid key, CancellationToken ct) =>
        await WithInnerAsync(inner => inner.GetSnapshotAsync(key, ct));

    public Task<RideshareMutationResult> CreateOfferAsync(
        Guid? eventSettingsId, TripSave save, CancellationToken ct = default) =>
        MutateAsync(inner => inner.CreateOfferAsync(eventSettingsId, save, ct));

    public Task<RideshareMutationResult> UpdateOfferAsync(Guid tripId, TripSave save, CancellationToken ct = default) =>
        MutateAsync(inner => inner.UpdateOfferAsync(tripId, save, ct));

    public Task<RideshareMutationResult> CancelOfferAsync(Guid tripId, CancellationToken ct = default) =>
        MutateAsync(inner => inner.CancelOfferAsync(tripId, ct));

    public Task<RideshareMutationResult> CreateRequestAsync(
        Guid? eventSettingsId, RequestSave save, CancellationToken ct = default) =>
        MutateAsync(inner => inner.CreateRequestAsync(eventSettingsId, save, ct));

    public Task<RideshareMutationResult> UpdateRequestAsync(Guid requestId, RequestSave save, CancellationToken ct = default) =>
        MutateAsync(inner => inner.UpdateRequestAsync(requestId, save, ct));

    public Task<RideshareMutationResult> CancelRequestAsync(Guid requestId, CancellationToken ct = default) =>
        MutateAsync(inner => inner.CancelRequestAsync(requestId, ct));

    public Task<RideshareMutationResult> ExpressInterestAsync(
        Guid tripId, Guid? requestId, int seats, string? message, CancellationToken ct = default) =>
        MutateAsync(inner => inner.ExpressInterestAsync(tripId, requestId, seats, message, ct));

    public Task<RideshareMutationResult> AcceptInterestAsync(Guid interestId, CancellationToken ct = default) =>
        MutateAsync(inner => inner.AcceptInterestAsync(interestId, ct));

    public Task<RideshareMutationResult> DeclineInterestAsync(Guid interestId, CancellationToken ct = default) =>
        MutateAsync(inner => inner.DeclineInterestAsync(interestId, ct));

    public Task<RideshareMutationResult> WithdrawInterestAsync(Guid interestId, CancellationToken ct = default) =>
        MutateAsync(inner => inner.WithdrawInterestAsync(interestId, ct));

    public Task<RideshareMutationResult> SaveSettingsAsync(
        Guid? eventSettingsId, RideshareSettingsData save, CancellationToken ct = default) =>
        MutateAsync(inner => inner.SaveSettingsAsync(eventSettingsId, save, ct));

    // Event metadata supplies the snapshot's name.
    public void EventSettingsChanged(Guid eventSettingsId) => Clear();

    // Static table: the erasure-coverage architecture test reads it from an
    // uninitialized instance. Every category is erased in full.
    private static readonly IReadOnlyDictionary<string, string?> Erasure =
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [RideshareService.RideshareTrips] = null,
            [RideshareService.RideshareRequests] = null,
            [RideshareService.RideshareInterests] = null,
        };

    public IReadOnlyDictionary<string, string?> ErasureDeclaration => Erasure;

    public Task<IReadOnlyList<UserDataSlice>> ContributeForUserAsync(Guid userId, CancellationToken ct) =>
        WithInnerAsync(inner => inner.ContributeForUserAsync(userId, ct));

    public Task EraseForUserAsync(Guid userId, CancellationToken ct) =>
        MutateAsync(inner => inner.EraseForUserAsync(userId, ct));

    public Task ReassignAsync(Guid mergedFromUserId, Guid mergedToUserId, Guid actorUserId, Instant now, CancellationToken ct) =>
        MutateAsync(inner => inner.ReassignAsync(mergedFromUserId, mergedToUserId, actorUserId, now, ct));

    // A repository write can commit before audit/notification work fails. Always evict
    // the previous snapshot, and let the original failure reach the caller.
    private Task MutateAsync(Func<IRideshareService, Task> work) =>
        MutateAsync(async inner =>
        {
            await work(inner);
            return true;
        });

    private async Task<T> MutateAsync<T>(Func<IRideshareService, Task<T>> work)
    {
        try
        {
            return await WithInnerAsync(work);
        }
        finally
        {
            Clear();
        }
    }

    private async Task<T> WithInnerAsync<T>(Func<IRideshareService, Task<T>> work)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var inner = scope.ServiceProvider.GetRequiredKeyedService<IRideshareService>(InnerServiceKey);
        return await work(inner);
    }
}
