using Humans.Cron.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Humans.Cron.Data.Configurations;

internal sealed class CronRunConfiguration : IEntityTypeConfiguration<CronRun>
{
    public void Configure(EntityTypeBuilder<CronRun> b)
    {
        b.ToTable("cron_runs");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.JobId).HasMaxLength(100).IsRequired();
        b.Property(x => x.Trigger).HasConversion<string>().HasMaxLength(16).IsRequired();
        b.Property(x => x.Result).HasConversion<string>().HasMaxLength(16).IsRequired();
        b.Property(x => x.ErrorType).HasMaxLength(200);
        b.HasIndex(x => new { x.JobId, x.StartedAt });
        b.HasIndex(x => x.StartedAt);
    }
}
