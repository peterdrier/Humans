using Humans.Base.Demo;
using Humans.Base.Interfaces;
using Humans.Tickets.Contracts;
using Humans.Under26.Services;
using Humans.Under26.Services.Demo;
using Humans.Under26.ViewComponents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Under26;

/// <summary>Owns no tables: Didit reads the ID, Grants holds the grant this section decides on.</summary>
public sealed class Section : SectionBase, ITicketsBuyBanner
{
    public override string DisplayName => "Under 26";

    /// <summary>The open Grants program with this source key is the one Under26 fills.</summary>
    internal const string SourceKey = "under-26";

    Type ITicketsBuyBanner.Banner => typeof(Under26BannerViewComponent);

    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<Under26Service>();
        services.AddDemoStory<Under26DemoStory>(configuration);
    }
}
