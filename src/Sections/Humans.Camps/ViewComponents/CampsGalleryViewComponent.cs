using Microsoft.AspNetCore.Mvc;

namespace Humans.Camps.ViewComponents;

internal sealed class CampsGalleryViewComponent : ViewComponent
{
    public IViewComponentResult Invoke() => View(new CampsSearchResultViewModel("Sample barrio", "sample-barrio"));
}
