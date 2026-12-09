using AwesomeAssertions;
using Humans.Agent.Services.Preload;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;
using Humans.Agent.Services;

namespace Humans.Agent.Tests;

public class AgentPreloadWarmupHostedServiceTests
{
    [HumansFact]
    public async Task WarmAsync_HostStopping_StopsPendingReads()
    {
        using var shutdown = new CancellationTokenSource();
        var lifetime = Substitute.For<Microsoft.Extensions.Hosting.IHostApplicationLifetime>();
        lifetime.ApplicationStopping.Returns(shutdown.Token);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var corpus = Substitute.For<IAgentPreloadCorpusBuilder>();
        corpus.BuildAsync(Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                var token = call.Arg<CancellationToken>();
                started.TrySetResult(token);
                await resume.Task.WaitAsync(TestContext.Current.CancellationToken);
                token.ThrowIfCancellationRequested();
                return "corpus";
            });
        var services = new ServiceCollection();
        services.AddSingleton(corpus);
        await using var sp = services.BuildServiceProvider();
        var svc = new AgentPreloadWarmupHostedService(
            lifetime, sp.GetRequiredService<IServiceScopeFactory>(), NullLogger<AgentPreloadWarmupHostedService>.Instance);

        var warming = svc.WarmAsync();
        var readToken = await started.Task;
        await shutdown.CancelAsync();
        resume.SetResult();
        await warming;

        readToken.Should().Be(shutdown.Token);
        await corpus.Received(1).BuildAsync(Arg.Any<CancellationToken>());
    }

    [HumansFact]
    public async Task WarmAsync_ReadThrows_IsSwallowed()
    {
        var corpus = Substitute.For<IAgentPreloadCorpusBuilder>();
        corpus.BuildAsync(Arg.Any<CancellationToken>())
            .Returns<string>(_ => throw new InvalidOperationException("github down"));

        var services = new ServiceCollection();
        services.AddSingleton(corpus);
        await using var sp = services.BuildServiceProvider();
        var scopes = sp.GetRequiredService<IServiceScopeFactory>();

        var svc = new AgentPreloadWarmupHostedService(
            Substitute.For<Microsoft.Extensions.Hosting.IHostApplicationLifetime>(),
            scopes,
            NullLogger<AgentPreloadWarmupHostedService>.Instance);

        // Must not throw despite the corpus builder failing.
        await svc.WarmAsync();
    }

}
