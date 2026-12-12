namespace Humans.Base.Interfaces;

/// <summary>
/// Counts HTTP responses since startup, including probes and static assets.
/// Reading the counts leaves the host's metrics stream intact.
/// </summary>
public interface IHttpStatusTracker
{
    /// <summary>Total responses observed since process start.</summary>
    long Total { get; }

    /// <summary>Count of responses per HTTP status code since process start.</summary>
    IReadOnlyDictionary<int, long> GetCounts();
}
