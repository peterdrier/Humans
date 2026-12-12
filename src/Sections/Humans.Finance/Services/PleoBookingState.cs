using Humans.Base.Authorization;
using Humans.Finance.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Finance.Services;

/// <summary>Process-wide: the current or last Pleo run (booking, receipts or corrections), for the page to follow.</summary>
internal sealed class PleoBookingState
{
    private readonly Lock _lock = new();
    private PleoBookingRunVm? _run;

    public PleoBookingRunVm? Run
    {
        get { lock (_lock) return _run; }
    }

    public void Publish(PleoBookingRunVm run)
    {
        lock (_lock) _run = run;
    }
}

/// <summary>Runs a Pleo run off the request, so it survives the page being left. One at a time, of any kind: a second
/// start while one is going is refused here, and <see cref="PleoBooking"/>'s own gate refuses any other caller. The run
/// is the system caller; the admin who started it travels as data.</summary>
internal sealed class PleoBookingRunner(
    IServiceScopeFactory scopes, ISystemCallerScope systemCaller, ILogger<PleoBookingRunner> logger)
{
    private int _running;

    public bool IsRunning => Volatile.Read(ref _running) == 1;

    public bool TryStart(PleoRunKind kind, int? limit, Guid actorUserId)
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) return false;
        using var detached = ExecutionContext.SuppressFlow();
        _ = Task.Run(async () =>
        {
            using var caller = systemCaller.Enter(nameof(PleoBookingRunner));
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<PleoBooking>()
                    .RunAsync(kind, limit, actorUserId, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Pleo {Kind} run failed", kind);
            }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
            }
        });
        return true;
    }
}
