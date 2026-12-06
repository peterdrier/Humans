using Humans.Base.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Humans.LLMs.Data;

internal sealed class LLMsDbContextFactory : SectionDesignTimeDbContextFactory<LLMsDbContext>
{
    protected override LLMsDbContext Create(DbContextOptions<LLMsDbContext> options) => new(options);
}
