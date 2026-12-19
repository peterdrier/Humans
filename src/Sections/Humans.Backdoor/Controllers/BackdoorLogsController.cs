using Humans.Backdoor.Filters;
using Humans.Backdoor.Services;
using Humans.Base.Extensions;
using Humans.Base.Logging;
using Microsoft.AspNetCore.Mvc;
using Serilog.Events;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Backdoor.Controllers;

[ApiController]
[Route("api/backdoor/logs")]
[ServiceFilter(typeof(BackdoorApiKeyAuthFilter))]
[BackdoorScope(BackdoorScope.AdminAndBoard)]
[AllowAnonymous]
internal sealed class BackdoorLogsController(InMemoryLogSink logSink) : ControllerBase
{
    [HttpGet]
    public IActionResult Get(
        [FromQuery] int count = 50,
        [FromQuery] string? minLevel = null)
    {
        count = count.ClampPageSize(max: 1000);

        LogEventLevel? minLogLevel = null;
        if (minLevel is not null)
        {
            minLogLevel = minLevel.ToUpper(System.Globalization.CultureInfo.InvariantCulture) switch
            {
                "WARNING" => LogEventLevel.Warning,
                "ERROR" => LogEventLevel.Error,
                "FATAL" => LogEventLevel.Fatal,
                _ => null,
            };

            if (!minLogLevel.HasValue)
                return BadRequest(new { error = $"Invalid minLevel '{minLevel}'. Valid values: Warning, Error, Fatal" });
        }

        var events = logSink.GetEvents(count, minLogLevel);

        var result = events.Select(e => new
        {
            Timestamp = e.Timestamp.UtcDateTime,
            Level = e.Level.ToString(),
            Message = e.RenderMessage(),
            Exception = e.Exception?.ToString(),
            UserId = CurrentUserEnricher.ExtractFromEvent(e),
        });

        return Ok(result);
    }
}
