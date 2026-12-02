using Humans.Cron.Data.Configurations;
using Humans.Cron.Domain;
using Microsoft.EntityFrameworkCore;

namespace Humans.Cron.Data;

internal sealed class CronDbContext(DbContextOptions<CronDbContext> options) : DbContext(options)
{
    public DbSet<CronRun> CronRuns => Set<CronRun>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.ApplyConfiguration(new CronRunConfiguration());
    }
}
