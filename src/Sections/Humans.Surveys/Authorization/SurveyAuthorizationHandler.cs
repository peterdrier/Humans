using Humans.Surveys.Services;
using Microsoft.AspNetCore.Authorization;

namespace Humans.Surveys.Authorization;

/// <summary>
/// Shapes the page and answers 403 before the service would refuse. The rule itself is
/// <see cref="SurveysCaller.CanAsync"/>, which the services also enforce.
/// </summary>
internal sealed class SurveyAuthorizationHandler(SurveysCaller caller)
    : AuthorizationHandler<SurveyOperationRequirement, SurveyDetail>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        SurveyOperationRequirement requirement,
        SurveyDetail resource)
    {
        if (await caller.CanAsync(requirement.Operation, resource.Status, resource.CreatedByUserId,
                resource.Editable.MadeForId, resource.Editable.ShareResults))
            context.Succeed(requirement);
    }
}
