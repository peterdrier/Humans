using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base.Constants;
using Humans.Camps.Contracts;
using Humans.CityPlanning.Authorization;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace Humans.CityPlanning.Tests;

public sealed class CityPlanningMapAdminHandlerTests : CityPlanningTestBase
{
    [HumansTheory]
    [InlineData(RoleNames.Admin, true)]
    [InlineData(CampsRoles.CampsAdmin, true)]
    [InlineData("Volunteer", false)]
    public async Task Handle_CallerRole_DecidesMapAdmin(string role, bool allowed)
    {
        ActAs(Guid.NewGuid(), role);
        var context = new AuthorizationHandlerContext([new CityPlanningMapAdminRequirement()], new ClaimsPrincipal(), null);

        await new CityPlanningMapAdminHandler(NewCaller()).HandleAsync(context);

        context.HasSucceeded.Should().Be(allowed);
    }

    [HumansFact]
    public async Task Handle_NoCaller_IsDenied()
    {
        Caller.AsNobody();
        var context = new AuthorizationHandlerContext([new CityPlanningMapAdminRequirement()], new ClaimsPrincipal(), null);

        await new CityPlanningMapAdminHandler(NewCaller()).HandleAsync(context);

        context.HasSucceeded.Should().BeFalse();
    }
}
