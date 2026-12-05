using AwesomeAssertions;
using Humans.Web.ExceptionHandlers;
using Microsoft.AspNetCore.Http;

namespace Humans.Web.Tests.Middleware;

public sealed class CancellationExceptionHandlerTests
{
    [HumansFact]
    public async Task TryHandleAsync_ClientAborted_Returns499()
    {
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();
        var context = new DefaultHttpContext { RequestAborted = aborted.Token };

        var handled = await new CancellationExceptionHandler()
            .TryHandleAsync(context, new OperationCanceledException(), CancellationToken.None);

        handled.Should().BeTrue();
        context.Response.StatusCode.Should().Be(499);
    }

    [HumansFact]
    public async Task TryHandleAsync_UpstreamTimeout_LeavesToGlobalHandler()
    {
        var context = new DefaultHttpContext();

        var handled = await new CancellationExceptionHandler()
            .TryHandleAsync(context, new TaskCanceledException(), CancellationToken.None);

        handled.Should().BeFalse();
    }
}
