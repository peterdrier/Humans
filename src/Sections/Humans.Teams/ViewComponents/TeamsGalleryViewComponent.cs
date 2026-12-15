using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace Humans.Teams.ViewComponents;

internal sealed class TeamsGalleryViewComponent(IStringLocalizer<TeamsResource> localizer) : ViewComponent
{
    public IViewComponentResult Invoke() => View(new TeamsSearchResultViewModel(localizer["Teams_Gallery_SampleDepartment"].Value, "sample-department"));
}
