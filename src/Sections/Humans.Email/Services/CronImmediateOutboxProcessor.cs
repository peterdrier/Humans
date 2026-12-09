using Humans.Base.Interfaces;
using Humans.Email.Jobs;

namespace Humans.Email.Services;

internal sealed class CronImmediateOutboxProcessor(ICronRunNow cron) : IImmediateOutboxProcessor
{
    // A run already going does nothing: the next minute's run sends what it missed.
    public void TriggerImmediate() =>
        cron.Start<ProcessEmailOutboxJob>("email-outbox-process", (job, ct) => job.ExecuteAsync(ct));
}
