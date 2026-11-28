using System.Net;
using AwesomeAssertions;
using Humans.Web.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Humans.Web.Tests.Authorization;

/// <summary>
/// The fallback authorization policy through the real pipeline: public surfaces stay public, everything else
/// challenges, and an unknown URL is still a 404 rather than a trip to the login page.
/// </summary>
public sealed class AnonymousRequestTests : IClassFixture<NoDatabaseFactory>
{
    private readonly HttpClient _client;

    public AnonymousRequestTests(NoDatabaseFactory factory)
    {
        _client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    [HumansTheory]
    [InlineData("/health/live")]
    [InlineData("/api/version")]
    [InlineData("/Account/Login")]
    public async Task PublicEndpoints_SignedOut_Answer(string path)
    {
        var response = await _client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [HumansTheory]
    [InlineData("/Admin")]
    [InlineData("/About/Staff")]
    public async Task OtherEndpoints_SignedOut_AreChallenged(string path)
    {
        var response = await _client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        response.Headers.Location!.PathAndQuery.Should().StartWith("/Account/Login");
    }

    [HumansTheory]
    [InlineData("/no-such-page")]
    [InlineData("/assets/no-such-file.js")]
    public async Task UnknownUrl_SignedOut_ReturnsNotFound(string path)
    {
        var response = await _client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
