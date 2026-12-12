using AwesomeAssertions;
using Humans.Base.Interfaces;
using Humans.Permissions.Contracts;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Camps.Tests.Authorization;

public sealed class FreeCampingPermissionTests
{
    [HumansFact]
    public void Permissions_FreeCamping_IsSystemWide()
    {
        ISectionPermissions section = new Section();

        section.Permissions.Should().ContainSingle(permission => permission.Key == "FreeCamping.Manage")
            .Which.OwnerKinds.Should().BeEmpty();
    }

    [HumansFact]
    public void Permissions_FreeCamping_DeclaresNoDefaultRoles()
    {
        Section.FreeCampingPermission.AdminRoles.Should().BeEmpty();
    }

    [HumansFact]
    public void AddPolicies_FreeCamping_RequiresDeclaredPermission()
    {
        var options = new AuthorizationOptions();
        ISectionPolicies section = new Section();

        section.AddPolicies(options);

        var policy = options.GetPolicy(Section.FreeCampingManage);
        policy.Should().NotBeNull();
        policy!.Requirements.Should().ContainSingle().Which.Should().BeOfType<PermissionRequirement>()
            .Which.Key.Should().Be(Section.FreeCampingPermission.Key);
    }
}
