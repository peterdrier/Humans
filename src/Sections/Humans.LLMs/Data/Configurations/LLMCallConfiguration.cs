using Humans.LLMs.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Humans.LLMs.Data.Configurations;

internal sealed class LLMCallConfiguration : IEntityTypeConfiguration<LLMCall>
{
    public void Configure(EntityTypeBuilder<LLMCall> b)
    {
        b.ToTable("llm_calls");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Caller).HasMaxLength(100).IsRequired();
        b.Property(x => x.Model).HasMaxLength(100).IsRequired();
        b.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(16).IsRequired();
        b.Property(x => x.Error).HasMaxLength(200);
        b.HasIndex(x => x.StartedAt);
    }
}
