using System.Security.Claims;
using AwesomeAssertions;
using Humans.Finance.Models;
using Humans.Finance.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NodaTime;
using NSubstitute;

namespace Humans.Finance.Tests;

/// <summary>A run started from an admin's request is the system caller and never sees that request.</summary>
public sealed class BookingRunnerCallerTests
{
    private readonly HttpContextAccessor _http = new();
    private readonly TestCallerContext _caller;
    private readonly IServiceScopeFactory _scopes = Substitute.For<IServiceScopeFactory>();
    private readonly TaskCompletionSource<(Guid? UserId, string? SystemName, HttpContext? Request)> _seen =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public BookingRunnerCallerTests()
    {
        _caller = new TestCallerContext(_http);
        // The run's first step opens its scope: record the caller there, then stop the run.
        _scopes.CreateScope().Returns(_ =>
        {
            _seen.TrySetResult((_caller.UserId, _caller.SystemName, _http.HttpContext));
            throw new InvalidOperationException("stop");
        });
        _http.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())], "Test")),
        };
    }

    [HumansFact]
    public async Task TryStart_PleoFromAdminRequest_RunsAsSystem()
    {
        new PleoBookingRunner(_scopes, _caller, NullLogger<PleoBookingRunner>.Instance)
            .TryStart(PleoRunKind.Book, null, Guid.NewGuid()).Should().BeTrue();

        var seen = await _seen.Task.WaitAsync(TimeSpan.FromSeconds(5), Xunit.TestContext.Current.CancellationToken);
        seen.Should().Be((null, nameof(PleoBookingRunner), null));
    }

    [HumansFact]
    public async Task TryStart_SepaFromAdminRequest_RunsAsSystem()
    {
        new SepaBookingRunner(_scopes, _caller, SystemClock.Instance, NullLogger<SepaBookingRunner>.Instance)
            .TryStart("a transfer", _ => Task.FromResult(new SepaBookingResult(true, "ok"))).Should().BeTrue();

        var seen = await _seen.Task.WaitAsync(TimeSpan.FromSeconds(5), Xunit.TestContext.Current.CancellationToken);
        seen.Should().Be((null, nameof(SepaBookingRunner), null));
    }
}
