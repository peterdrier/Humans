using Microsoft.Extensions.DependencyInjection;
using Humans.Base.Extensions;
using Humans.Base.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Humans.Users.Contracts;

namespace Humans.Base.Controllers;

/// <summary>Authenticated by default; a public action or controller says so with <c>[AllowAnonymous]</c>.</summary>
[Authorize]
public abstract class HumansControllerBase(IUserService userService) : Controller
{
    protected IUserService UserService => userService;

    protected Guid? GetCurrentUserId() => User.GetUserId();

    protected bool IsAuthenticated()
    {
        return User.Identity?.IsAuthenticated == true;
    }

    protected async ValueTask<UserInfo?> GetCurrentUserInfoAsync()
    {
        var id = GetCurrentUserId();
        return id is null ? null : await userService.GetUserInfoAsync(id.Value);
    }

    protected async ValueTask<UserInfo?> FindUserInfoByIdAsync(Guid userId)
    {
        return await userService.GetUserInfoAsync(userId);
    }

    protected async Task<(IActionResult? ErrorResult, UserInfo User)> RequireCurrentUserAsync()
    {
        return await ResolveCurrentUserAsync(NotFound);
    }

    protected async Task<(IActionResult? ErrorResult, UserInfo User)> ResolveCurrentUserOrChallengeAsync()
    {
        return await ResolveCurrentUserAsync(Challenge);
    }

    protected async Task<(IActionResult? ErrorResult, UserInfo User)> ResolveCurrentUserOrUnauthorizedAsync()
    {
        return await ResolveCurrentUserAsync(Unauthorized);
    }

    private async Task<(IActionResult? ErrorResult, UserInfo User)> ResolveCurrentUserAsync(Func<IActionResult> onMissing)
    {
        var user = await GetCurrentUserInfoAsync();
        if (user is not null && user.IsTombstone)
        {
            HttpContext.RequestServices?.GetService<ILogger<HumansControllerBase>>()?
                .LogWarning("Refused current-user resolution for unavailable account {UserId}", user.Id);
            user = null;
        }
        return user is null ? (onMissing(), null!) : (null, user);
    }

    protected void SetSuccess(string message)
    {
        TempData[TempDataKeys.SuccessMessage] = message;
    }

    protected void SetError(string message)
    {
        TempData[TempDataKeys.ErrorMessage] = message;
    }

    protected void SetInfo(string message)
    {
        TempData[TempDataKeys.InfoMessage] = message;
    }
}
