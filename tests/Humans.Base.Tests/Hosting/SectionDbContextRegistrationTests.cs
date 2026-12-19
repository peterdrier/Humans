using AwesomeAssertions;
using Humans.Base.Data;
using Humans.Base.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using NSubstitute;
using Xunit;

namespace Humans.Base.Tests.Hosting;

public sealed class SectionDbContextRegistrationTests
{
    [HumansFact]
    public async Task SaveChanges_ScopedContext_InterceptsOnce()
    {
        using var provider = CreateProvider(Environments.Production);
        using var scope = provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<RegistrationDbContext>();

        await AssertSavesAsync(context, provider.GetRequiredService<CountingInterceptor>());
    }

    [HumansFact]
    public async Task SaveChanges_FactoryContext_InterceptsOnce()
    {
        using var provider = CreateProvider(Environments.Production);
        var factory = provider.GetRequiredService<IDbContextFactory<RegistrationDbContext>>();
        await using var context = await factory.CreateDbContextAsync();

        await AssertSavesAsync(context, provider.GetRequiredService<CountingInterceptor>());
    }

    [HumansTheory]
    [InlineData("Development", true)]
    [InlineData("Production", false)]
    public void Registration_Scopes_SharesConfiguredOptions(string environment, bool diagnostics)
    {
        using var provider = CreateProvider(environment);
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        var context = first.ServiceProvider.GetRequiredService<RegistrationDbContext>();
        var factory = provider.GetRequiredService<IDbContextFactory<RegistrationDbContext>>();
        using var created = factory.CreateDbContext();
        var options = provider.GetRequiredService<DbContextOptions<RegistrationDbContext>>();

        first.ServiceProvider.GetRequiredService<RegistrationDbContext>().Should().BeSameAs(context);
        second.ServiceProvider.GetRequiredService<RegistrationDbContext>().Should().NotBeSameAs(context);
        second.ServiceProvider.GetRequiredService<IDbContextFactory<RegistrationDbContext>>()
            .Should().BeSameAs(factory);
        first.ServiceProvider.GetRequiredService<DbContextOptions<RegistrationDbContext>>()
            .Should().BeSameAs(options);
        context.GetService<IDbContextOptions>().Should().BeSameAs(options);
        created.GetService<IDbContextOptions>().Should().BeSameAs(options);
        var core = options.FindExtension<CoreOptionsExtension>()!;
        core.IsSensitiveDataLoggingEnabled.Should().Be(diagnostics);
        core.DetailedErrorsEnabled.Should().Be(diagnostics);
        core.Interceptors.Should().ContainSingle(i => i is QueryMonitoringInterceptor);
    }

    private static ServiceProvider CreateProvider(string environment)
    {
        var host = Substitute.For<IHostEnvironment>();
        host.EnvironmentName.Returns(environment);
        var services = new ServiceCollection();
        services.AddSingleton(host);
        services.AddSingleton(_ => NpgsqlDataSource.Create("Host=localhost;Database=humans;Username=humans"));
        services.AddSingleton<QueryStatistics>();
        services.AddSingleton<QueryMonitoringInterceptor>();
        services.AddSingleton<CountingInterceptor>();
        services.AddSingleton<IInterceptor>(sp => sp.GetRequiredService<CountingInterceptor>());
        services.AddSectionDbContext<RegistrationDbContext>("registration");
        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true,
        });
    }

    private static async Task AssertSavesAsync(RegistrationDbContext context, CountingInterceptor interceptor)
    {
        // Suppression exercises EF's interceptor pipeline without connecting to a database.
        AssertSyncSave(context, interceptor);
        (await context.SaveChangesAsync()).Should().Be(7);
        interceptor.AsyncCalls.Should().Be(1);
    }

    private static void AssertSyncSave(RegistrationDbContext context, CountingInterceptor interceptor)
    {
        context.SaveChanges().Should().Be(7);
        interceptor.SyncCalls.Should().Be(1);
    }

    private sealed class RegistrationDbContext(DbContextOptions<RegistrationDbContext> options) : DbContext(options);

    private sealed class CountingInterceptor : SaveChangesInterceptor
    {
        public int SyncCalls { get; private set; }
        public int AsyncCalls { get; private set; }

        public override InterceptionResult<int> SavingChanges(
            DbContextEventData eventData, InterceptionResult<int> result)
        {
            SyncCalls++;
            return InterceptionResult<int>.SuppressWithResult(7);
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            AsyncCalls++;
            return ValueTask.FromResult(InterceptionResult<int>.SuppressWithResult(7));
        }
    }
}
