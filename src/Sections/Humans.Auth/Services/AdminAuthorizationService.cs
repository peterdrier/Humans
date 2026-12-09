using Humans.Auth.Data;
using Humans.Auth.Contracts;
using Humans.Base.Authorization;
using Humans.Base.Constants;
using NodaTime;

namespace Humans.Auth.Services;

internal sealed class AdminAuthorizationService(
    ICurrentUserContext currentUser,
    ISystemRoleRepository systemRoles,
    IClock clock) : IAdminAuthorizationService
{
    public async Task RequireCurrentUserIsAdminAsync(CancellationToken cancellationToken = default)
    {
        var userId = currentUser.UserId
            ?? throw new UnauthorizedAccessException("An authenticated user is required.");

        var isAdmin = await systemRoles.HasActiveRoleAsync(
            userId,
            [RoleNames.Admin],
            clock.GetCurrentInstant(),
            cancellationToken);

        if (!isAdmin)
            throw new UnauthorizedAccessException("A full Admin role is required.");
    }
}
