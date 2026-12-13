using Humans.Base.Interfaces;
using Humans.Problems.Services;
using Humans.Problems.ViewComponents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Problems;

public sealed class Section : SectionBase, ISectionChrome
{
    public override void Register(IServiceCollection services, IConfiguration configuration) =>
        services.AddScoped<ProblemsProvider>();

    IEnumerable<ChromeComponent> ISectionChrome.Components() =>
        [new(ChromeSlots.AdminProblems, typeof(ProblemsViewComponent))];
}
