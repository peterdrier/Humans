using Humans.Base.Extensions;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Base.Controllers;

/// <summary>
/// Base class for JSON API controllers; MVC controllers that render views or use TempData take
/// <see cref="HumansControllerBase"/> (<c>memory/code/controller-base-conventions.md</c>). Use the cache-resident
/// helpers below, not new <c>UserManager.GetUserAsync(User)</c> calls; an action that needs a tracked <c>User</c>
/// entity injects <c>UserManager</c> itself.
/// Authenticated by default; a public action or controller says so with <c>[AllowAnonymous]</c>.
/// </summary>
[Authorize]
public abstract class ApiControllerBase(IUserService userService) : ControllerBase
{
    protected IUserService UserService => userService;

    /// <summary>
    /// The signed-in user's id, read from the auth cookie. A merged or deleted account never reaches an ordinary
    /// action (the membership filter walls it), so this id needs no lookup; null only on an anonymous request.
    /// </summary>
    protected Guid? GetCurrentUserId() => User.GetUserId();

    /// <summary>The signed-in user's record, for an action that needs more than <see cref="GetCurrentUserId"/>.</summary>
    protected async Task<UserInfo?> GetCurrentUserInfoAsync()
    {
        var id = GetCurrentUserId();
        return id is null ? null : await userService.GetUserInfoAsync(id.Value);
    }

    protected async Task<UserInfo?> FindUserInfoByIdAsync(Guid userId)
    {
        return await userService.GetUserInfoAsync(userId);
    }
}
