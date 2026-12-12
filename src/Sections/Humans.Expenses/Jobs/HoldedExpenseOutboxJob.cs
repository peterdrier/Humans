using Humans.Base.Interfaces;
using Humans.Expenses.Services;

namespace Humans.Expenses.Jobs;

internal sealed class HoldedExpenseOutboxJob(
    IExpenseReportBackgroundProcessor expenses) : IRecurringJob
{
    private const int BatchSize = 100;

    public Task ExecuteAsync(CancellationToken cancellationToken = default) =>
        expenses.DrainHoldedOutboxAsync(BatchSize, cancellationToken);
}
