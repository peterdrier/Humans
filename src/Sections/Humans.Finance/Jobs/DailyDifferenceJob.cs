using Humans.Base.Interfaces;
using Humans.Finance.Services;

namespace Humans.Finance.Jobs;

/// <summary>Stores the day's point of the chart on /Finance/ToDo. Mirrors only: no Holded, Pleo or Stripe call.</summary>
internal sealed class DailyDifferenceJob(FinanceTodoService todo, ILogger<DailyDifferenceJob> logger) : IRecurringJob
{
    internal const string JobId = "finance-daily-difference";

    public async Task ExecuteAsync(CancellationToken cancellationToken = default)
    {
        if (await todo.RecordDailyDifferenceAsync(cancellationToken) is { } difference)
            logger.LogInformation("Account difference recorded: {Difference} EUR. See /Finance/ToDo.", difference);
        else
            logger.LogWarning("Account difference not recorded: no cash account has a known source balance.");
    }
}
