using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Humans.Base.Interfaces.Metering;
using Humans.Base.Metering;

namespace Humans.Base.Services.Metering;

/// <summary>
/// Singleton <see cref="IMeters"/>. Leaf node in the DI graph — only dependency
/// is <see cref="ILogger{TCategoryName}"/>. Owns a single
/// <c>System.Diagnostics.Metrics.Meter("Humans.Metrics")</c> instrument under
/// which every declared gauge is automatically OpenTelemetry-exported through
/// the existing <c>AddMeter("Humans.Metrics")</c> subscription in
/// <c>Program.cs</c>.
/// </summary>
public sealed class MetersService(ILogger<MetersService> logger) : IMeters, IDisposable
{
    private readonly Meter _otelMeter = new("Humans.Metrics");
    private readonly ConcurrentDictionary<string, Registration> _registrations = new(StringComparer.Ordinal);

    public IMeter Declare(string name, MeterMetadata metadata)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(metadata);

        // Publishing a gauge can synchronously notify a listener that declares it again.
        var candidate = new Registration(metadata);
        var registration = _registrations.GetOrAdd(name, candidate);
        if (ReferenceEquals(registration, candidate))
        {
            _otelMeter.CreateObservableGauge(
                name,
                observeValue: () => registration.Current,
                unit: metadata.Unit,
                description: metadata.Description);

            logger.LogDebug(
                "Registered gauge {GaugeName} (unit={Unit}, description={Description})",
                name, metadata.Unit, metadata.Description);
        }
        else if (registration.Metadata != metadata)
        {
            logger.LogWarning(
                "Gauge {GaugeName} re-declared with different metadata; keeping original. " +
                "Original: unit={OriginalUnit}, description={OriginalDescription}. " +
                "Ignored: unit={IgnoredUnit}, description={IgnoredDescription}",
                name,
                registration.Metadata.Unit, registration.Metadata.Description,
                metadata.Unit, metadata.Description);
        }

        return registration;
    }

    public void Dispose()
    {
        _otelMeter.Dispose();
    }

    private sealed class Registration(MeterMetadata metadata) : IMeter
    {
        private int _current;

        public MeterMetadata Metadata { get; } = metadata;
        public int Current => Volatile.Read(ref _current);

        public void Set(int value) => Volatile.Write(ref _current, value);
    }
}
