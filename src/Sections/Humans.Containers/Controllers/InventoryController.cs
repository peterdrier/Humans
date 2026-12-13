using Humans.Base.Authorization;
using Humans.Base.Controllers;
using Humans.Containers.Contracts;
using Humans.Containers.Services;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;

namespace Humans.Containers.Controllers;

[Authorize(Policy = PolicyNames.CityPlanningMapAdmin)]
[Route("Containers/Admin")]
internal sealed class InventoryController(
    Service containers,
    IUserService users,
    IStringLocalizer<ContainersResource> localizer) : HumansControllerBase(users)
{
    [HttpGet("")]
    public async Task<IActionResult> Index()
    {
        var all = await containers.GetAllAsync();
        return View(all.OrderBy(c => c.OwnerName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.RegistrationNumber, StringComparer.Ordinal)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList());
    }

    [HttpGet("Edit/{id:guid?}")]
    public async Task<IActionResult> Edit([FromRoute] Guid? id)
    {
        var container = id is { } key ? await containers.GetByIdAsync(key) : null;
        if (id.HasValue && container is null) return NotFound();
        return await EditorAsync(container);
    }

    [HttpPost("Edit/{id:guid?}")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(55 * 1024 * 1024)]
    public async Task<IActionResult> Edit([FromRoute] Guid? id, InventoryForm form)
    {
        var container = id is { } key ? await containers.GetByIdAsync(key) : null;
        if (id.HasValue && container is null) return NotFound();

        if (ModelState.IsValid && form.ToInventoryData() is { } data)
        {
            var result = id.HasValue
                ? await containers.UpdateAsync(id.Value, data)
                : await containers.CreateAsync(data);
            if (result.ErrorKey is null)
            {
                SetSuccess($"Saved {form.Name}.");
                return RedirectToAction(nameof(Index));
            }

            ModelState.AddModelError(result.ErrorField ?? nameof(form.Owner), localizer[result.ErrorKey, result.ErrorArgs ?? []].Value);
        }
        else if (ModelState.IsValid)
            ModelState.AddModelError(nameof(form.Owner), "Choose a camp or department.");

        if (form.Images.Count > 0 || form.RemoveImageIds.Count > 0)
            ModelState.AddModelError("", "Select any photos to add or remove again before saving.");
        var draft = container ?? new ContainerDto(Guid.Empty, null, "", null, []);
        return await EditorAsync(draft with
        {
            Name = form.Name,
            Description = form.Description,
            RegistrationNumber = form.RegistrationNumber,
        }, form.Owner);
    }

    private async Task<IActionResult> EditorAsync(ContainerDto? container, string? owner = null)
    {
        var options = await containers.GetOwnersAsync(container);
        return View(nameof(Edit), new InventoryEditor(container, owner, options
            .OrderBy(o => o.IsDepartment).ThenBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ToList()));
    }
}

internal sealed record InventoryEditor(ContainerDto? Container, string? Owner, IReadOnlyList<InventoryOwner> Options);

internal sealed class InventoryForm : ContainerFormModel
{
    public string? Owner { get; set; }
    public string? RegistrationNumber { get; set; }

    internal ContainerData? ToInventoryData()
    {
        var parts = Owner?.Split(':');
        if (parts is not ["camp" or "department", var value] || !Guid.TryParse(value, out var id)) return null;

        var department = string.Equals(parts[0], "department", StringComparison.Ordinal);
        return ToContainerData(department ? null : id) with
        {
            Inventory = new(department ? id : null, RegistrationNumber),
        };
    }
}
