using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Humans.Camps.Data.Configurations;

internal sealed class CampingPlanConfiguration : IEntityTypeConfiguration<CampingPlan>
{
    public void Configure(EntityTypeBuilder<CampingPlan> builder)
    {
        builder.ToTable("camping_plans");
        builder.HasIndex(p => new { p.EventSettingsId, p.UserId }).IsUnique();
        builder.Property(p => p.Choice).HasConversion<string>().HasMaxLength(50).IsRequired();
        builder.Property(p => p.Visibility).HasConversion<string>().HasMaxLength(50).IsRequired();
        builder.HasOne<CampMember>().WithMany().HasForeignKey(p => p.CampMemberId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
