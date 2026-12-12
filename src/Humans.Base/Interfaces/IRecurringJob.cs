namespace Humans.Base.Interfaces;

/// <summary>A job Cron runs on its schedule or from the Run now button.</summary>
public interface IRecurringJob
{
    Task ExecuteAsync(CancellationToken cancellationToken = default);
}
