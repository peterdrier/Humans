using AwesomeAssertions;
using Humans.Web.Hosting;
using Microsoft.AspNetCore.Http;

namespace Humans.Web.Tests.Hosting;

public sealed class StartupHaltPageTests
{
    [HumansFact]
    public async Task WriteAsync_AnyRequest_Answers503()
    {
        var context = new DefaultHttpContext();
        using var body = new MemoryStream();
        context.Response.Body = body;

        await StartupHaltPage.WriteAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        System.Text.Encoding.UTF8.GetString(body.ToArray()).Should().Contain("Start-up halted");
    }
}
