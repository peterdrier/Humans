using Humans.Base.Interfaces;
using Humans.Email.Jobs;

namespace Humans.Email.Services;

internal sealed class CronImmediateOutboxProcessor(ICronRunNow cron) : IImmediateOutboxProcessor
{
    public void TriggerImmediate() =>
        cron.Run<ProcessEmailOutboxJob>("email-outbox-process", (job, ct) => job.ExecuteAsync(ct));
}
