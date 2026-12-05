using System.Net;
using AwesomeAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Humans.Integration.Tests.Infrastructure;

/// <summary><c>/api/version</c> answers without a database, so it stays a usable liveness probe.</summary>
public sealed class ApiVersionDatabaseIndependenceTests(HumansTestDatabase database)
{
    [HumansFact]
    public async Task ApiVersion_RespondsAfterDatabaseBecomesUnreachable()
    {
        var dbName = $"test_{Guid.NewGuid():N}";
        var connectionString = await database.CloneTemplateAsync(dbName, CancellationToken.None);

        await using var factory = new HumansWebApplicationFactory(connectionString);
        await factory.InitializeAsync();
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var healthy = await client.GetAsync("/api/version");
        healthy.StatusCode.Should().Be(HttpStatusCode.OK);

        // A database that disappears after boot.
        await database.DropDatabaseAsync(dbName, CancellationToken.None);

        var afterOutage = await client.GetAsync("/api/version");
        afterOutage.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
