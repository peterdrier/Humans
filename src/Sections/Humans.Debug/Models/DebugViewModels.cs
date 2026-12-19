using Humans.Base.Configuration;

namespace Humans.Debug.Models;

/// <summary>A backfill with nothing left pending.</summary>
internal enum BackfillState { Done }

/// <summary>A configuration group with every setting set.</summary>
internal enum ConfigGroupState { AllSet }

/// <summary>An inactive section that running code still consumes.</summary>
internal enum SectionState { Unmet }

/// <summary>The value is already masked for display.</summary>
internal sealed class ConfigurationItemViewModel
{
    public string Section { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public bool IsSet { get; set; }
    public string? DisplayValue { get; set; }
    public bool IsSensitive { get; set; }
    public string Importance { get; set; } = "optional";
    public string EnvironmentVariable { get; set; } = string.Empty;

    /// <summary>Rows sharing one instance are one credential.</summary>
    public CredentialSetup? Setup { get; set; }
}

internal sealed class DbStatsViewModel
{
    public long TotalQueryCount { get; set; }
    public List<DbStatEntryViewModel> Entries { get; set; } = [];
}

internal sealed class DbStatEntryViewModel
{
    public string Operation { get; set; } = string.Empty;
    public string Table { get; set; } = string.Empty;
    public long Count { get; set; }
    public double AverageMs { get; set; }
    public double MaxMs { get; set; }
    public double TotalMs { get; set; }
}

internal sealed class CacheStatsViewModel
{
    public long TotalHits { get; set; }
    public long TotalMisses { get; set; }
    public int TotalActiveEntries { get; set; }

    public double OverallHitRatePercent => TotalHits + TotalMisses > 0
        ? Math.Round(TotalHits * 100.0 / (TotalHits + TotalMisses), 1)
        : 0;

    public List<CacheStatEntryViewModel> Entries { get; set; } = [];

    /// <summary>TrackedCache decorators have no TTL, so they track invalidation count instead.</summary>
    public List<DecoratorCacheStatEntryViewModel> DecoratorEntries { get; set; } = [];
}

internal sealed class CacheStatEntryViewModel
{
    public string KeyType { get; set; } = string.Empty;
    public long Hits { get; set; }
    public long Misses { get; set; }
    public double HitRatePercent { get; set; }
    public int ActiveEntries { get; set; }
    public string Ttl { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
}

internal sealed class DecoratorCacheStatEntryViewModel
{
    public string Name { get; set; } = string.Empty;
    public int Entries { get; set; }
    public long Hits { get; set; }
    public long Misses { get; set; }
    public long KeyRemovals { get; set; }
    public long BulkInvalidations { get; set; }
    public double HitRatePercent { get; set; }
    public bool IsWarmedUp { get; set; }
}
