using AwesomeAssertions;
using Humans.Web.Hosting;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Humans.Web.Tests.Hosting;

public sealed class StartupHaltPageTests
{
    [HumansFact]
    public async Task WriteAsync_AnyRequest_Answers503WithTheReason()
    {
        var context = new DefaultHttpContext();
        using var body = new MemoryStream();
        context.Response.Body = body;

        await StartupHaltPage.WriteAsync(context, "The data copy teams.x failed: <boom>");

        context.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        System.Text.Encoding.UTF8.GetString(body.ToArray())
            .Should().Contain("The data copy teams.x failed: &lt;boom&gt;");
    }
}
