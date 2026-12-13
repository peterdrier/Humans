using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;

namespace Humans.Events.ViewComponents;

internal sealed class EventsGalleryViewComponent(IConfiguration configuration) : ViewComponent
{
    public IViewComponentResult Invoke() => configuration.GetValue<bool>("Features:Events")
        ? View(new EventsSearchResultViewModel("Sample workshop", "Art"))
        : Content(string.Empty);
}
