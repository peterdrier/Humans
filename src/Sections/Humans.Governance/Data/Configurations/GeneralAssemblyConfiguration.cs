using Humans.Governance.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Humans.Governance.Data.Configurations;

internal sealed class GeneralAssemblyConfiguration : IEntityTypeConfiguration<GeneralAssembly>
{
    public void Configure(EntityTypeBuilder<GeneralAssembly> builder)
    {
        builder.ToTable("governance_general_assemblies");

        builder.HasKey(a => a.Id);

        builder.Property(a => a.StartsAt).IsRequired();

        builder.Property(a => a.Location)
            .IsRequired()
            .HasMaxLength(500);

        GovernanceJson.LocalizedText(builder, a => a.Intro);

        builder.Property(a => a.CreatedAt).IsRequired();
        builder.Property(a => a.UpdatedAt).IsRequired();
    }
}
