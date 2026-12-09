using Humans.Base.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Infrastructure;

namespace Humans.Web.Filters;

/// <summary>
/// Answers <see cref="AccessDeniedException"/> with 403: JSON for an <c>[ApiController]</c> (the Backdoor REST API among
/// them), the access-denied page for everything else, as a failed <c>[Authorize]</c> does.
/// </summary>
public sealed class AccessDeniedExceptionFilter : IExceptionFilter
{
    public void OnException(ExceptionContext context)
    {
        if (context.Exception is not AccessDeniedException denied)
            return;

        context.Result = context.ActionDescriptor.EndpointMetadata.OfType<IApiBehaviorMetadata>().Any()
            ? new ObjectResult(new { error = denied.Message }) { StatusCode = StatusCodes.Status403Forbidden }
            : new ForbidResult();
        context.ExceptionHandled = true;
    }
}
