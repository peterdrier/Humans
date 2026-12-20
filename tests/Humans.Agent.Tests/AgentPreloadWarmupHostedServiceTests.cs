using Humans.Agent.Services.Preload;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Humans.Agent.Services;

namespace Humans.Agent.Tests;

public class AgentPreloadWarmupHostedServiceTests
{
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
