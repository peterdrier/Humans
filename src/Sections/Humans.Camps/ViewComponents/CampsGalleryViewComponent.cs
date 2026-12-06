using Microsoft.AspNetCore.Mvc;

namespace Humans.Camps.ViewComponents;

/// <summary>
/// The widget gallery's Camps samples. The search-result row renders nothing for an unresolved key, so it is keyed
/// off the first real camp of the public year; null when the environment holds none.
/// </summary>
internal sealed class CampsGalleryViewComponent(ICampService campService) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync()
    {
        var settings = await campService.GetSettingsAsync();
        var camps = await campService.GetCampsForYearAsync(settings.PublicYear);
        return View(new CampsGalleryViewModel(camps.FirstOrDefault()?.Id));
    }
}

internal sealed record CampsGalleryViewModel(Guid? CampId);
