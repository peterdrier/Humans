using System.Net;
using System.Text.Json;
using Humans.Base.Extensions;
using Humans.Integration.Tests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace Humans.Integration.Tests.Localization;

/// <summary>Playwright's private host. No connection string, external URL or existing database is accepted.</summary>
public sealed class ScreenDemo : IAsyncDisposable
{
    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder("postgres:16-alpine")
        .WithCreateParameterModifier(c =>
        {
            var ports = c.HostConfig?.PortBindings ?? throw new InvalidOperationException("No Postgres port binding.");
            foreach (var binding in ports.Values.SelectMany(b => b))
                binding.HostIP = IPAddress.Loopback.ToString();
        }).Build();

    private DemoFactory? _factory;

    private ScreenDemo() { }

    public static async Task<ScreenDemo> StartAsync(string path)
    {
        var demo = new ScreenDemo();
        try
        {
            await demo.BootAsync(path);
            return demo;
        }
        catch
        {
            await demo.DisposeAsync();
            throw;
        }
    }

    private async Task BootAsync(string path)
    {
        await _database.StartAsync();
        _factory = new DemoFactory(_database.GetConnectionString());
        _factory.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await _factory.InitializeAsync();

        var addresses = _factory.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
        var url = addresses.Addresses.Single();
        _factory.ClientOptions.BaseAddress = new Uri(url);
        var fixture = await ScreenFixture.CreateAsync(_factory);
        var samples = await ScreenScenarios.CreateAsync(_factory, fixture);
        var catalog = SweepRouteCatalog.Build(_factory.Services, new ScreenExamples(fixture, samples));
        var routes = catalog.Crawlable.Select(r => new
        {
            r.Url,
            r.Template,
            r.Actor,
            Action = $"{r.Controller}/{r.Action}",
            Audience = r.Audience.ToString(),
            File = r.IsFile,
        });
        var manifest = new { url, cultures = CultureCatalog.SupportedCultureCodes, fixture, routes };
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        await JsonSerializer.SerializeAsync(output, manifest, JsonSerializerOptions.Web);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_factory is not null)
                await _factory.DisposeAsync();
        }
        finally
        {
            await _database.DisposeAsync();
        }
    }

    private sealed class DemoFactory(string connectionString) : HumansWebApplicationFactory(connectionString)
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            ScreenFixture.Configure(builder);
        }
    }
}
