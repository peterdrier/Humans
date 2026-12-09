using AwesomeAssertions;
using Humans.Base.Authorization;
using Humans.Web.Filters;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;

namespace Humans.Web.Tests.Filters;

public sealed class AccessDeniedExceptionFilterTests
{
    [HumansFact]
    public void OnException_MvcAction_ForbidsToAccessDeniedPage()
    {
        var context = Context(new AccessDeniedException(), apiController: false);

        new AccessDeniedExceptionFilter().OnException(context);

        context.Result.Should().BeOfType<ForbidResult>();
        context.ExceptionHandled.Should().BeTrue();
    }

    [HumansFact]
    public void OnException_ApiController_ReturnsJson403()
    {
        var context = Context(new AccessDeniedException("Not yours."), apiController: true);

        new AccessDeniedExceptionFilter().OnException(context);

        var result = context.Result.Should().BeOfType<ObjectResult>().Subject;
        result.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        result.Value.Should().BeEquivalentTo(new { error = "Not yours." });
        context.ExceptionHandled.Should().BeTrue();
    }

    [HumansFact]
    public void OnException_OtherException_LeavesUnhandled()
    {
        var context = Context(new InvalidOperationException(), apiController: false);

        new AccessDeniedExceptionFilter().OnException(context);

        context.Result.Should().BeNull();
        context.ExceptionHandled.Should().BeFalse();
    }

    private static ExceptionContext Context(Exception exception, bool apiController) =>
        new(
            new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor
            {
                EndpointMetadata = apiController ? [new ApiControllerAttribute()] : [],
            }),
            [])
        {
            Exception = exception,
        };
}
