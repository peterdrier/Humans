using System.Reflection;
using System.Security.Claims;
using AwesomeAssertions;
using Humans.Base.Constants;
using Humans.Base.Interfaces;
using Humans.Finance.Contracts;
using Humans.Finance.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Humans.Finance.Tests;

/// <summary>The close-out recons are read pages: whoever reads Finance sees them, nobody else does, and no action
/// on them loosens the class policy.</summary>
public class FinanceReconAuthorizationTests
{
    private static readonly IAuthorizationService Authorization = BuildAuthorization();

    private static IAuthorizationService BuildAuthorization()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(options => ((ISectionPolicies)new Section()).AddPolicies(options));
        return services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();
    }

    private static ClaimsPrincipal User(params string[] roles) => new(new ClaimsIdentity(
        roles.Select(r => new Claim(ClaimTypes.Role, r)).Append(new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())),
        authenticationType: "test"));

    [HumansTheory]
    [InlineData(nameof(FinanceController.SupplierRecon))]
    [InlineData(nameof(FinanceController.ToDo))]
    [InlineData(nameof(FinanceController.TaxForms))]
    [InlineData(nameof(FinanceController.StripeRecon))]
    [InlineData(nameof(FinanceController.Statements))]
    public void ReconActions_GetOnly_UnderFinanceRead(string action)
    {
        var method = typeof(FinanceController).GetMethod(action)!;

        method.GetCustomAttribute<HttpGetAttribute>().Should().NotBeNull();
        method.GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull();
        method.GetCustomAttribute<AuthorizeAttribute>().Should().BeNull("the class's FinancePolicies.Read applies");
        typeof(FinanceController).GetCustomAttribute<AuthorizeAttribute>(inherit: false)!.Policy.Should().Be(FinancePolicies.Read);
    }

    [HumansTheory]
    [InlineData(nameof(FinanceController.AddToDoItem))]
    [InlineData(nameof(FinanceController.MarkToDoItemDone))]
    public void ToDoWrites_PostOnly_UnderFinanceManage(string action)
    {
        var method = typeof(FinanceController).GetMethod(action)!;

        method.GetCustomAttribute<HttpPostAttribute>().Should().NotBeNull();
        method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>().Should().NotBeNull();
        method.GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull();
        method.GetCustomAttribute<AuthorizeAttribute>()!.Policy.Should().Be(FinancePolicies.Manage);
    }

    [HumansTheory]
    [InlineData(RoleNames.Board, false)]
    [InlineData(FinanceRoles.FinanceAdmin, true)]
    [InlineData(RoleNames.Admin, true)]
    [InlineData("SomeNonAdminRole", false)]
    public async Task FinanceManage_Roles_BoardOnlyReads(string role, bool allowed)
    {
        (await Authorization.AuthorizeAsync(User(role), FinancePolicies.Manage)).Succeeded.Should().Be(allowed);
    }

    [HumansTheory]
    [InlineData(RoleNames.Board, true)]
    [InlineData(FinanceRoles.FinanceAdmin, true)]
    [InlineData(RoleNames.Admin, true)]
    [InlineData("TeamsAdmin", false)]
    [InlineData("SomeNonAdminRole", false)]
    public async Task FinanceRead_Roles_BoardReadsOthersDenied(string role, bool allowed)
    {
        var result = await Authorization.AuthorizeAsync(User(role), FinancePolicies.Read);

        result.Succeeded.Should().Be(allowed);
    }

    [HumansFact]
    public async Task FinanceRead_NoRoles_Denied()
    {
        (await Authorization.AuthorizeAsync(User(), FinancePolicies.Read)).Succeeded.Should().BeFalse();
        (await Authorization.AuthorizeAsync(new ClaimsPrincipal(new ClaimsIdentity()), FinancePolicies.Read))
            .Succeeded.Should().BeFalse();
    }
}
