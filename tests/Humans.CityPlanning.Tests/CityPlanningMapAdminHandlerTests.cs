using System.Security.Claims;
using AwesomeAssertions;
using Humans.CityPlanning.Authorization;
using Humans.CityPlanning.Contracts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using NSubstitute;
using Humans.Users.Contracts;
using Xunit;

namespace Humans.CityPlanning.Tests;

public sealed class CityPlanningMapAdminHandlerTests
{
    [HumansTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TeamAccess_MissingAccount_IsDenied(bool exists)
    {
        var cookieId = Guid.NewGuid();
        var survivorId = Guid.NewGuid();
        var users = Substitute.For<IUserService>();
        users.GetUserInfoAsync(cookieId, Arg.Any<CancellationToken>())
            .Returns(exists ? UserInfo.Create(new User { Id = survivorId }, [], [], profile: null) : null);
        var cityPlanning = Substitute.For<ICityPlanningService>();
        cityPlanning.IsCityPlanningTeamMemberAsync(exists ? survivorId : cookieId, Arg.Any<CancellationToken>())
            .Returns(true);
        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, cookieId.ToString())], "test"));
        var context = new AuthorizationHandlerContext([new CityPlanningMapAdminRequirement()], principal, null);
        var handler = new CityPlanningMapAdminHandler(cityPlanning, users, new HttpContextAccessor());

        await handler.HandleAsync(context);

        context.HasSucceeded.Should().Be(exists);
        if (!exists) cityPlanning.ReceivedCalls().Should().BeEmpty();
    }

}
