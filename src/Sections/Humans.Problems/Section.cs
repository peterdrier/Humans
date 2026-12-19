using Humans.Base.Interfaces;
using Humans.Base.Models.Tables;
using Humans.Problems.Services;
using Humans.Problems.ViewComponents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Problems;

public sealed class Section : SectionBase, ISectionChrome
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        EnumBadgeMap.Register(new Dictionary<Enum, string>
        {
            [ProblemUrgency.Urgent] = "bg-danger",
            [ProblemUrgency.NeedsAttention] = "bg-warning text-dark",
        });

        services.AddScoped<ProblemsProvider>();
    }

    IEnumerable<ChromeComponent> ISectionChrome.Components() =>
        [new(ChromeSlots.AdminProblems, typeof(ProblemsViewComponent))];
}
