using Humans.Base.Extensions;
using Humans.Users.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Humans.Base.Controllers;

/// <summary>JSON endpoints require authentication by default. For views and TempData use <see cref="HumansControllerBase"/>.</summary>
[Authorize]
public abstract class ApiControllerBase(IUserService userService) : ControllerBase
{
    protected IUserService UserService => userService;

    /// <summary>Reads the claim without a lookup. Missing or malformed identifiers return null.</summary>
    protected Guid? GetCurrentUserId() => User.GetUserId();

    protected async Task<UserInfo?> FindUserInfoByIdAsync(Guid userId)
    {
        return await userService.GetUserInfoAsync(userId);
    }
}
