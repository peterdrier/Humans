using Humans.Base.Interfaces;
using Humans.Tour.ViewComponents;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Tour;

public sealed class Section : SectionBase, ISectionMemberDashboard, ISectionNav
{
    public override void Register(IServiceCollection services, IConfiguration configuration)
    {
    }

    IEnumerable<ChromeComponent> ISectionMemberDashboard.Components() =>
    [
        new ChromeComponent(ChromeSlots.MemberDashboard, typeof(TourCardViewComponent), Weight: 100),
    ];

    IEnumerable<MemberNavItem> ISectionNav.Items() =>
    [
        new(
            "LinkPreview_Tour_Title",
            Controller: "Tour",
            Action: "Index",
            Weight: 1000,
            Visible: (_, user) => user.Identity?.IsAuthenticated != true),
    ];
}
