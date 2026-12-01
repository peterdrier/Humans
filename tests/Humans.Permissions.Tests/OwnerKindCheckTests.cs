using AwesomeAssertions;
using Humans.Permissions.Services;
using Humans.Testing;
using Xunit;

namespace Humans.Permissions.Tests;

public sealed class OwnerKindCheckTests
{
    [HumansFact]
    public void Validate_DistinctKinds_Passes() =>
        FluentActions.Invoking(() => OwnerKindCheck.Validate(["Team", "Workgroup"])).Should().NotThrow();

    [HumansFact]
    public void Validate_SameKindDifferentCase_Throws() =>
        FluentActions.Invoking(() => OwnerKindCheck.Validate(["Team", "team"]))
            .Should().Throw<InvalidOperationException>().WithMessage("*more than once*");

    [HumansTheory]
    [InlineData("")]
    [InlineData("Team:Camp")]
    [InlineData("Work group")]
    public void Validate_NotLettersOrDigits_Throws(string kind) =>
        FluentActions.Invoking(() => OwnerKindCheck.Validate([kind]))
            .Should().Throw<InvalidOperationException>().WithMessage("*letters or digits*");
}
