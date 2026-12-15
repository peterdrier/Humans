using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace Humans.Camps.ViewComponents;

internal sealed class CampsGalleryViewComponent(IStringLocalizer<CampsResource> localizer) : ViewComponent
{
    public IViewComponentResult Invoke() => View(new CampsSearchResultViewModel(localizer["Camps_Gallery_SampleBarrio"].Value, "sample-barrio"));
}
