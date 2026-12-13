using Microsoft.AspNetCore.Mvc;

namespace Humans.Teams.ViewComponents;

internal sealed class TeamsGalleryViewComponent : ViewComponent
{
    public IViewComponentResult Invoke() => View(new TeamsSearchResultViewModel("Sample department", "sample-department"));
}
