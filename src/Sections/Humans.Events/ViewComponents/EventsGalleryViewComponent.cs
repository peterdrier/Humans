using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Localization;

namespace Humans.Events.ViewComponents;

internal sealed class EventsGalleryViewComponent(IConfiguration configuration, IStringLocalizer<EventsResource> localizer) : ViewComponent
{
    public IViewComponentResult Invoke() => configuration.GetValue<bool>("Features:Events")
        ? View(new EventsSearchResultViewModel(localizer["Events_Gallery_SampleTitle"].Value, localizer["Events_Gallery_SampleCategory"].Value))
        : Content(string.Empty);
}
