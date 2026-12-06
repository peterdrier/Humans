using AwesomeAssertions;
using Humans.Permissions.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace Humans.Web.Tests.Infrastructure;

/// <summary>
/// Each section picks its own owner kind key, with no central list, so a clash is caught here at build time
/// (never at boot: the app always starts). The 50 matches the owner kind columns where owners are stored.
/// </summary>
public sealed class OwnerKindKeyTests
{
    [HumansFact]
    public async Task OwnerKindKeys_Each_IsShortLettersOrDigits()
    {
        var kinds = await KindsAsync();

        kinds.Should().NotBeEmpty();
        kinds.Should().OnlyContain(k => k.Length > 0 && k.Length <= 50 && k.All(char.IsAsciiLetterOrDigit));
    }

    [HumansFact]
    public async Task OwnerKindKeys_IgnoringCase_AreUnique() =>
        (await KindsAsync()).Should().OnlyHaveUniqueItems(k => k.ToUpperInvariant());

    private static async Task<List<string>> KindsAsync()
    {
        await using var factory = new NoDatabaseFactory();
        return factory.Services.GetServices<IOwnerKind>().Select(k => k.Kind).ToList();
    }
}
