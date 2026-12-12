using Humans.Base.Extensions;
using Serilog.Core;
using Serilog.Events;

namespace Humans.Base.Logging;

public sealed class CurrentUserEnricher : ILogEventEnricher
{
    public const string UserIdProperty = "UserId";

    private readonly IHttpContextAccessor? _explicitAccessor;
    private readonly bool _useExplicit;

    public CurrentUserEnricher() { }

    /// <summary>Passing null explicitly disables request lookup.</summary>
    public CurrentUserEnricher(IHttpContextAccessor? httpContextAccessor)
    {
        _explicitAccessor = httpContextAccessor;
        _useExplicit = true;
    }

    /// <summary>Serilog constructs the enricher before the host supplies this accessor. Read it at log time.</summary>
    public static IHttpContextAccessor? StaticAccessor { get; set; }

    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        var accessor = _useExplicit ? _explicitAccessor : StaticAccessor;
        var user = accessor?.HttpContext?.User;
        var userId = user?.Identity?.IsAuthenticated == true ? user.GetUserId() : null;
        logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty(UserIdProperty, userId));
    }

    /// <summary>Accept both GUID and string scalars from Serilog.</summary>
    public static Guid? ExtractFromEvent(LogEvent logEvent)
    {
        if (!logEvent.Properties.TryGetValue(UserIdProperty, out var prop) || prop is not ScalarValue scalar)
            return null;

        return scalar.Value switch
        {
            Guid g => g,
            string s when Guid.TryParse(s, out var parsed) => parsed,
            _ => null,
        };
    }
}
