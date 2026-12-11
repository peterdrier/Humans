using System.Collections.Concurrent;
using Humans.Base.Interfaces.Caching;
using Humans.Base.Threading;
using Microsoft.Extensions.Hosting;

namespace Humans.Base.Caching;

/// <summary>
/// Thread-safe in-memory cache primitive used by Singleton caching decorators (CachingUserService, etc).
/// Implements <see cref="IHostedService"/>: warmOnStartup=true → StartAsync calls WarmAllAsync.
/// Inherit for single-dict decorators, compose for multi-dict. Each instance surfaces as <see cref="ICacheStats"/>.
/// </summary>
public class TrackedCache<TKey, TValue> : IHostedService, ICacheStats where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, TValue> _dict = new();
    private readonly Lock _mutationGate = new();
    private long _mutationGeneration;
    private readonly bool _warmOnStartup;
    private readonly TrackedLock _warmLock;
    private readonly ILogger _logger;
    private volatile bool _warmedUp;
    private long _hits;
    private long _misses;
    private long _keyRemovals;
    private long _bulkInvalidations;

    public string Name { get; }

    /// <summary>Constructs a TrackedCache.</summary>
    /// <param name="name">Stable identifier for /Debug/CacheStats.</param>
    /// <param name="warmOnStartup">When true, StartAsync triggers WarmAllAsync; load-all readers call EnsureWarmedAsync on demand.</param>
    /// <param name="logger">Surfaces startup-warmup failures at Warning before they're swallowed — see memory/architecture/no-startup-guards.md.</param>
    public TrackedCache(string name, bool warmOnStartup, ILogger logger)
    {
        Name = name;
        _warmOnStartup = warmOnStartup;
        _logger = logger;
        _warmLock = new TrackedLock($"{name}.WarmLock");
    }

    public int Entries => _dict.Count;
    public long Hits => Interlocked.Read(ref _hits);
    public long Misses => Interlocked.Read(ref _misses);
    public long KeyRemovals => Interlocked.Read(ref _keyRemovals);
    public long BulkInvalidations => Interlocked.Read(ref _bulkInvalidations);

    public double HitRatePercent => Hits + Misses > 0
        ? Math.Round(Hits * 100.0 / (Hits + Misses), 1)
        : 0;

    /// <summary>True once WarmAllAsync has completed; resets on Clear. Readers use EnsureWarmedAsync, not this directly. Surfaced on <c>/Debug/CacheStats</c> as a "Warmed" indicator.</summary>
    public bool IsWarmedUp => _warmedUp;

    /// <summary>Moves on every change to the held entries, a clear included. Readers that derive their own index compare it.</summary>
    public long Generation => Interlocked.Read(ref _mutationGeneration);

    /// <summary>Live snapshot of cached values; concurrent-safe iteration, not a copy.</summary>
    public ICollection<TValue> Values => _dict.Values;

    /// <summary>Live read-only view for bulk consumption. Does NOT increment hit/miss counters — use <see cref="TryGet"/> for tracked access.</summary>
    public IReadOnlyDictionary<TKey, TValue> AsReadOnlyDictionary => _dict;

    /// <summary>
    /// True if the cache contains an entry for <paramref name="key"/>. Does not
    /// count as a hit or miss.
    /// </summary>
    public bool ContainsKey(TKey key) => _dict.ContainsKey(key);

    /// <summary>
    /// Point-in-time snapshot of all key/value pairs. Safe to iterate under
    /// concurrent mutation — used by cascading-eviction paths that need to
    /// walk one cache to decide what to invalidate in another.
    /// </summary>
    public KeyValuePair<TKey, TValue>[] Snapshot() => _dict.ToArray();

    /// <summary>
    /// Cache lookup. Increments <see cref="Hits"/> on success,
    /// <see cref="Misses"/> on miss.
    /// </summary>
    public bool TryGet(TKey key, out TValue value)
    {
        if (_dict.TryGetValue(key, out value!))
        {
            Interlocked.Increment(ref _hits);
            return true;
        }
        Interlocked.Increment(ref _misses);
        value = default!;
        return false;
    }

    /// <summary>
    /// Upsert. Does not affect counters — used by load-on-miss paths and
    /// refresh-after-write paths that have already gone through their own
    /// hit/miss accounting (or are bulk warmup).
    /// </summary>
    public void Set(TKey key, TValue value)
    {
        lock (_mutationGate)
        {
            _mutationGeneration++;
            _dict[key] = value;
            OnMutated();
        }
    }

    /// <summary>
    /// Called after every mutation of the dict (<see cref="Set"/>, <see cref="Clear"/>,
    /// and the removing branches of <see cref="Invalidate"/> and <see cref="DeleteKey"/>;
    /// <see cref="Replace"/> and <see cref="ReplaceAsync"/> route through those).
    /// Subclasses that maintain an index derived from the whole dict override this to
    /// mark it dirty. Default is a no-op.
    /// </summary>
    protected virtual void OnMutated() { }

    /// <summary>
    /// Lazy-cache evict — drops the entry; the next read lazy-loads. The
    /// right primitive for caches with <c>warmOnStartup: false</c> where
    /// there is no all-rows invariant to preserve.
    ///
    /// <para>On a warmed cache (<c>warmOnStartup: true</c>) this is a misuse
    /// — removing a row that still exists breaks the all-rows invariant. As
    /// a defensive guard the warmed flag is cleared so the next load-all
    /// read drives a full re-warm. The right primitives on a warmed cache
    /// are <see cref="DeleteKey"/> (row is genuinely gone) or
    /// <see cref="Replace"/> / <see cref="ReplaceAsync"/> (row was updated).</para>
    /// </summary>
    public bool Invalidate(TKey key)
    {
        lock (_mutationGate)
        {
            _mutationGeneration++;
            if (_dict.TryRemove(key, out _))
            {
                Interlocked.Increment(ref _keyRemovals);
                if (_warmOnStartup) _warmedUp = false;
                OnMutated();
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Tombstone a key whose source row is gone. Drops the entry without
    /// touching <see cref="IsWarmedUp"/> — the all-rows invariant is
    /// preserved precisely because the underlying row no longer exists, so
    /// a warmed cache with N-1 entries after this call is still correct.
    /// The right primitive for warmed caches when a deletion is confirmed.
    /// </summary>
    public bool DeleteKey(TKey key)
    {
        lock (_mutationGate)
        {
            _mutationGeneration++;
            if (_dict.TryRemove(key, out _))
            {
                Interlocked.Increment(ref _keyRemovals);
                OnMutated();
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// Replace an entry with a caller-supplied value, preserving the warmed
    /// invariant. Use when the caller has the new value in hand (e.g. just
    /// rebuilt it from a write path). For reload-from-source semantics use
    /// <see cref="ReplaceAsync"/>.
    /// </summary>
    public void Replace(TKey key, TValue value) => Set(key, value);

    /// <summary>
    /// Replace an entry by reloading via <see cref="LoadRowAsync"/>. If the
    /// loader returns null (row was deleted), the entry is tombstoned via
    /// <see cref="DeleteKey"/>. The replacement primitive for warmed caches
    /// that have a per-key loader. A failed reload evicts the old value and
    /// marks warmed caches cold so the next read retries from source.
    /// An intervening cache mutation also discards the row for retry: the
    /// loaded snapshot must not overwrite a newer refresh or restore a deletion.
    /// </summary>
    public async Task<TValue?> ReplaceAsync(TKey key, CancellationToken ct = default)
    {
        long generation;
        lock (_mutationGate) generation = _mutationGeneration;
        TValue? loaded;
        try
        {
            loaded = await LoadRowAsync(key, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }
        catch
        {
            // A committed write may have changed or created this row. Retry from
            // source on the next read, even when the key was never cached.
            if (_warmOnStartup) _warmedUp = false;
            Invalidate(key);
            throw;
        }

        lock (_mutationGate)
        {
            if (generation != _mutationGeneration)
            {
                if (_warmOnStartup) _warmedUp = false;
                Invalidate(key);
            }
            else if (loaded is not null) Set(key, loaded);
            else DeleteKey(key);
        }
        return loaded;
    }

    /// <summary>
    /// Clear the entire dict and flip <see cref="IsWarmedUp"/> back to false.
    /// Increments <see cref="BulkInvalidations"/> by one regardless of how
    /// many entries were present. The flag is flipped before the dict is
    /// emptied so a concurrent reader that races a clear sees "cold" (and
    /// triggers re-warm via <see cref="EnsureWarmedAsync"/>) rather than "warm
    /// with an empty dict".
    /// </summary>
    public void Clear()
    {
        lock (_mutationGate)
        {
            _mutationGeneration++;
            _warmedUp = false;
            _dict.Clear();
            Interlocked.Increment(ref _bulkInvalidations);
            OnMutated();
        }
    }

    public void ResetCounters()
    {
        Interlocked.Exchange(ref _hits, 0);
        Interlocked.Exchange(ref _misses, 0);
        Interlocked.Exchange(ref _keyRemovals, 0);
        Interlocked.Exchange(ref _bulkInvalidations, 0);
    }

    /// <summary>
    /// Test seam: marks the cache warmed without <see cref="WarmAllAsync"/>, so tests that seed it through
    /// <see cref="Set"/> can exercise load-all reads.
    /// </summary>
    internal void MarkWarmedForTesting() => _warmedUp = true;

    /// <summary>
    /// Subclasses override to populate the cache with all current rows. Called
    /// once at startup (when <c>warmOnStartup: true</c>) and again on demand
    /// for caches whose subclass invokes <see cref="EnsureWarmedAsync"/> after
    /// a <see cref="Clear"/>. Use the supplied publisher to populate; do not touch
    /// the warmed flag — the base manages it via <see cref="EnsureWarmedAsync"/>.
    /// Publish rows only through <paramref name="publish"/> so overlapping mutations
    /// discard this attempt and retry the complete snapshot, including derived indexes.
    /// Default is a no-op (for caches with no all-rows model).
    /// </summary>
    protected virtual Task WarmAllAsync(Action<TKey, TValue> publish, CancellationToken ct) => Task.CompletedTask;

    /// <summary>
    /// Idempotent warmup with semaphore-coalesced concurrency. Calls the
    /// subclass's <see cref="WarmAllAsync"/> and flips <see cref="IsWarmedUp"/>
    /// on a mutation-free publication. Interrupted attempts reload under the same warmup lock.
    /// Called by <see cref="IHostedService.StartAsync"/> at app
    /// startup; load-all readers call it on demand to recover from a
    /// <see cref="Clear"/> or a startup that failed to warm.
    /// </summary>
    protected async Task EnsureWarmedAsync(CancellationToken ct)
    {
        if (_warmedUp) return;
        using var _ = await _warmLock.AcquireAsync(_logger, ct);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            long generation;
            lock (_mutationGate)
            {
                if (_warmedUp) return;
                generation = _mutationGeneration;
            }
            var interrupted = false;
            void Publish(TKey key, TValue value)
            {
                lock (_mutationGate)
                {
                    if (generation != _mutationGeneration)
                    {
                        interrupted = true;
                        return;
                    }
                    Set(key, value);
                    generation = _mutationGeneration;
                }
            }

            try
            {
                await WarmAllAsync(Publish, ct);
                ct.ThrowIfCancellationRequested();
            }
            catch
            {
                // A later successful warmup must not inherit rows from an aborted snapshot.
                Clear();
                throw;
            }
            lock (_mutationGate)
            {
                if (!interrupted && generation == _mutationGeneration)
                {
                    _warmedUp = true;
                    return;
                }
                Clear();
            }
        }
    }

    Task IHostedService.StartAsync(CancellationToken ct) =>
        _warmOnStartup ? StartupWarmAsync(ct) : Task.CompletedTask;

    /// <summary>
    /// Wraps <see cref="EnsureWarmedAsync"/> so warmup exceptions are logged and
    /// swallowed: the host MUST boot even if the DB is briefly unavailable
    /// (no-startup-guards HARD RULE). Lazy on-demand reads re-trigger warmup
    /// via <see cref="EnsureWarmedAsync"/>, which is idempotent.
    /// </summary>
    private async Task StartupWarmAsync(CancellationToken ct)
    {
        try
        {
            await EnsureWarmedAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                "TrackedCache startup warmup failed; falling back to lazy on-demand warm. Cache: {CacheName}. {ExceptionType}: {ExceptionMessage}",
                Name,
                ex.GetType().Name,
                ex.Message);
        }
    }

    Task IHostedService.StopAsync(CancellationToken ct) => Task.CompletedTask;

    /// <summary>
    /// Capture before fetching rows. Publications share one load: their own inserts remain valid,
    /// but an intervening eviction, refresh or publication from another load stops further publication.
    /// </summary>
    protected Action<TKey, TValue> CreateLoadPublisher()
    {
        long generation;
        lock (_mutationGate) generation = _mutationGeneration;

        return (key, value) =>
        {
            lock (_mutationGate)
            {
                if (generation != _mutationGeneration) return;
                Set(key, value);
                generation = _mutationGeneration;
            }
        };
    }

    /// <summary>
    /// Standard "miss → load → set" cached read. Increments hit/miss via
    /// <see cref="TryGet"/>. Subclasses override <see cref="LoadRowAsync"/> to
    /// plug in their per-key loader; the default returns null (load-all-only
    /// caches do not support per-key fetch). The loader receives cancellation;
    /// a completed result may be published after the caller stops waiting.
    /// </summary>
    public async ValueTask<TValue?> GetAsync(TKey key, CancellationToken ct = default)
    {
        Action<TKey, TValue> publish;
        lock (_mutationGate)
        {
            if (TryGet(key, out var hit)) return hit;
            publish = CreateLoadPublisher();
        }
        var loaded = await LoadRowAsync(key, ct).ConfigureAwait(false);
        if (loaded is not null) publish(key, loaded);
        return loaded;
    }

    /// <summary>Per-key loader for <see cref="GetAsync"/>; the default has no per-key fetch path.</summary>
    protected virtual ValueTask<TValue?> LoadRowAsync(TKey key, CancellationToken ct) =>
        ValueTask.FromResult<TValue?>(default);
}
