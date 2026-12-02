using Humans.Governance.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Humans.Governance.Data.Configurations;

internal sealed class AssemblyVoteOptionConfiguration : IEntityTypeConfiguration<AssemblyVoteOption>
{
    public void Configure(EntityTypeBuilder<AssemblyVoteOption> builder)
    {
        builder.ToTable("governance_assembly_vote_options");

        builder.HasKey(o => o.Id);

        builder.Property(o => o.Order).IsRequired();

        builder.Property(o => o.Key)
            .IsRequired()
            .HasMaxLength(100);

        GovernanceJson.LocalizedText(builder, o => o.Label);

        // A bare user id, no foreign key: users belong to another section.
        builder.Property(o => o.UserId);

        builder.Property(o => o.Url).HasMaxLength(2000);

        builder.HasOne(o => o.Vote)
            .WithMany(v => v.Options)
            .HasForeignKey(o => o.VoteId)
            .OnDelete(DeleteBehavior.Cascade);

        // No unique index on Key: it is Board-editable text, and row identity lives on Id columns
        // only. Duplicate keys are rejected by IsDraftValid as a validation message instead.
    }
}
