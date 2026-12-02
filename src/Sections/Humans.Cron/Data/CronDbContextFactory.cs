using Humans.Base.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Humans.Cron.Data;

internal sealed class CronDbContextFactory : SectionDesignTimeDbContextFactory<CronDbContext>
{
    protected override CronDbContext Create(DbContextOptions<CronDbContext> options) => new(options);
}
