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

    /// <summary>The signed-in user's id. An <c>[AllowAnonymous]</c> action reads <see cref="GetCurrentUserId"/> (HUM0074).</summary>
    /// <exception cref="InvalidOperationException">No signed-in id: the action is not behind <c>[Authorize]</c>.</exception>
    protected Guid CurrentUserId => GetCurrentUserId()
        ?? throw new InvalidOperationException("No signed-in user id. An [AllowAnonymous] action reads GetCurrentUserId().");

    /// <summary>For an <c>[AllowAnonymous]</c> action: the signed-in user's id, or null for a visitor. Reads the claim without a lookup.</summary>
    protected Guid? GetCurrentUserId() => User.GetUserId();

    protected bool IsAuthenticated()
    {
        return User.Identity?.IsAuthenticated == true;
    }

    /// <summary>The signed-in user's record, for an action that needs more than <see cref="GetCurrentUserId"/>.</summary>
    protected async ValueTask<UserInfo?> GetCurrentUserInfoAsync()
    {
        var id = GetCurrentUserId();
        return id is null ? null : await userService.GetUserInfoAsync(id.Value);
    }

    protected async ValueTask<UserInfo?> FindUserInfoByIdAsync(Guid userId)
    {
        return await userService.GetUserInfoAsync(userId);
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
