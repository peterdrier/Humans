using AwesomeAssertions;
using Humans.Base.Interfaces;
using Humans.Problems.Contracts;
using Humans.Problems.Services;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Humans.Problems.Tests;

public sealed class ProblemsProviderTests
{
    [HumansFact]
    public async Task GetProblems_FailedCheck_KeepsHealthyRows()
    {
        var failed = Substitute.For<IProblemsFanout>();
        failed.GetProblemsAsync(default).ThrowsAsync(new IOException("Restricted detail"));
        var healthy = Substitute.For<IProblemsFanout>();
        healthy.GetProblemsAsync(default).Returns([Row("other/one")]);
        var provider = new ProblemsProvider([failed, healthy], NullLogger<ProblemsProvider>.Instance);

        var result = await provider.GetProblemsAsync(default);

        result.Incomplete.Should().BeTrue();
        result.Problems.Should().ContainSingle().Which.Key.Should().Be("other/one");
    }

    [HumansFact]
    public async Task GetProblems_DuplicateKeys_RendersOnce()
    {
        var first = Substitute.For<IProblemsFanout>();
        first.GetProblemsAsync(default).Returns([Row("one/key"), Row("one/urgent", TileSeverity.Critical)]);
        var second = Substitute.For<IProblemsFanout>();
        second.GetProblemsAsync(default).Returns([Row("one/key"), Row("two/key")]);
        var provider = new ProblemsProvider([first, second], NullLogger<ProblemsProvider>.Instance);

        var result = await provider.GetProblemsAsync(default);

        result.Problems.Select(p => p.Key).Should().Equal("one/urgent", "one/key", "two/key");
        result.Incomplete.Should().BeFalse();
    }

    [HumansTheory]
    [Xunit.InlineData("https://example.com")]
    [Xunit.InlineData("//example.com")]
    [Xunit.InlineData("/\\example.com")]
    [Xunit.InlineData("javascript:alert(1)")]
    public async Task GetProblems_UnsafeDestination_OmitsRow(string url)
    {
        var contributor = Substitute.For<IProblemsFanout>();
        contributor.GetProblemsAsync(default).Returns([Row("one/key") with { ActionUrl = url }]);
        var result = await new ProblemsProvider([contributor], NullLogger<ProblemsProvider>.Instance).GetProblemsAsync(default);
        result.Incomplete.Should().BeTrue();
        result.Problems.Should().BeEmpty();
    }

    [HumansFact]
    public async Task GetProblems_CallerCancelled_Propagates()
    {
        using var cancellation = new CancellationTokenSource();
        var contributor = Substitute.For<IProblemsFanout>();
        await cancellation.CancelAsync();
        var provider = new ProblemsProvider([contributor], NullLogger<ProblemsProvider>.Instance);
        var act = () => provider.GetProblemsAsync(cancellation.Token);
        (await act.Should().ThrowAsync<OperationCanceledException>()).Which.CancellationToken.Should().Be(cancellation.Token);
    }

    [HumansFact]
    public async Task GetProblems_EmptyChecks_IsComplete()
    {
        var contributor = Substitute.For<IProblemsFanout>();
        contributor.GetProblemsAsync(default).Returns([]);
        var result = await new ProblemsProvider([contributor], NullLogger<ProblemsProvider>.Instance).GetProblemsAsync(default);
        result.Problems.Should().BeEmpty();
        result.Incomplete.Should().BeFalse();
    }

    private static Problem Row(string key, TileSeverity severity = TileSeverity.Warning) =>
        new(key, "Example", severity, "Needs attention", "Review", "/Example");
}
