using Humans.Store.Services;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Store.Authorization;

/// <summary>Asks <see cref="StoreCaller"/>, which holds the rules the services enforce.</summary>
internal sealed class OrderAuthorizationHandler(StoreCaller storeCaller)
    : AuthorizationHandler<OrderOperationRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        OrderOperationRequirement requirement)
    {
        if (OrderAccess.Of(context.Resource) is { } order && await storeCaller.CanAsync(order, requirement))
            context.Succeed(requirement);
    }
}
