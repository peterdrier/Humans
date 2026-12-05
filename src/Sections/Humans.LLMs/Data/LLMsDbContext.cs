using Humans.LLMs.Data.Configurations;
using Humans.LLMs.Domain;
using Microsoft.EntityFrameworkCore;

namespace Humans.LLMs.Data;

internal sealed class LLMsDbContext(DbContextOptions<LLMsDbContext> options) : DbContext(options)
{
    public DbSet<LLMCall> LLMCalls => Set<LLMCall>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.ApplyConfiguration(new LLMCallConfiguration());
    }
}
