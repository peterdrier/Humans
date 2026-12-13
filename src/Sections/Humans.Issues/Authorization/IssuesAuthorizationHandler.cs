using Humans.Issues.Contracts;
using Humans.Issues.Services;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Issues.Authorization;

/// <summary>
/// The page's view of the handle rule, asked of <see cref="IssuesCaller"/>, which the service also uses. Shapes the
/// page and answers 403 before the service would answer 404.
/// </summary>
internal sealed class IssuesAuthorizationHandler(IssuesCaller caller)
    : AuthorizationHandler<IssuesOperationRequirement, IssueDetail>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        IssuesOperationRequirement requirement,
        IssueDetail resource)
    {
        if (await caller.CanHandleAsync(resource.Section))
            context.Succeed(requirement);
    }
}
