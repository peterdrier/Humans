using Humans.Base.Interfaces;
using Humans.Monitor.Jobs;
using Humans.Monitor.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Monitor;

public sealed class Section : SectionBase, ISectionJobs
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<IDriveActivityMonitorService, DriveActivityMonitorService>();

        services.AddScoped<DriveActivityMonitorJob>();
    }

    IEnumerable<RecurringJobDescriptor> ISectionJobs.Jobs(IServiceProvider services)
    {
        yield return new RecurringJobDescriptor(
            "monitor-drive-activity", typeof(DriveActivityMonitorJob), "0 * * * *",
            "Checks Google Drive's activity log for permission changes made outside Humans, and raises an alert for each.");
    }
}
