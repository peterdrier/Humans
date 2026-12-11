using Humans.Base.Demo;
using Humans.Base.Interfaces;
using Humans.Tickets.Contracts;
using Humans.YoungAdult.Services;
using Humans.YoungAdult.Services.Demo;
using Humans.YoungAdult.ViewComponents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.YoungAdult;

/// <summary>Owns no tables: Didit reads the ID, Grants holds the grant this section decides on.</summary>
public sealed class Section : SectionBase, ITicketsBuyBanner
{
    public override string DisplayName => "Young Adult";

    /// <summary>The open Grants program with this source key is the one YoungAdult fills.</summary>
    internal const string SourceKey = "young-adult";

    Type ITicketsBuyBanner.Banner => typeof(YoungAdultBannerViewComponent);

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<YoungAdultService>();
        services.AddDemoStory<YoungAdultDemoStory>(configuration);
    }
}
