using Humans.Base.Interfaces;
using Humans.Search.Mcp;
using Humans.Search.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Search;

public sealed class Section : SectionBase, ISectionNav
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ISearchService, SearchService>();
        services.AddMcpServer().WithTools<SearchTool>();
    }

    IEnumerable<MemberNavItem> ISectionNav.Items() =>
    [
        new(
            "LinkPreview_Search_Title",
            Controller: "Search",
            Action: "Index",
            Weight: 0,
            IconCssClass: "fa-solid fa-magnifying-glass",
            Visible: (_, user) => user.Identity?.IsAuthenticated == true),
    ];
}
