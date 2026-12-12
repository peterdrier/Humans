using Humans.Base.Interfaces;
using Humans.Finance.Services;

namespace Humans.Finance.Jobs;

internal sealed class SepaBankBookingJob(IFinanceAdminService finance) : IRecurringJob
{
    public Task ExecuteAsync(CancellationToken cancellationToken = default) =>
        finance.RunSepaBookingSweepAsync(cancellationToken);
}
