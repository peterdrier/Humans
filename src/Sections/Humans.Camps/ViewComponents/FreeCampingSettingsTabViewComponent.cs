using Microsoft.AspNetCore.Mvc;

namespace Humans.Camps.ViewComponents;

internal sealed class FreeCampingSettingsTabViewComponent(ICampManagement camps) : ViewComponent
{
    public async Task<IViewComponentResult> InvokeAsync() =>
        View(await camps.GetFreeCampingAsync());
}
