using Humans.Base.Extensions;
using Humans.Surveys.Contracts;
using Humans.Surveys.Services;
using Microsoft.AspNetCore.Authorization;
using Humans.Users.Contracts;

namespace Humans.Surveys.Authorization;

/// <summary>
/// The browser's copy of the rule <see cref="SurveyService"/> also enforces: it shapes the page and answers 403 before
/// the service would throw. Who runs a survey and who reads its results comes from <see cref="SurveyAccess"/>.
/// </summary>
internal sealed class SurveyAuthorizationHandler(IUserService users, SurveyAccess access)
    : AuthorizationHandler<SurveyOperationRequirement, SurveyDetail>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        SurveyOperationRequirement requirement,
        SurveyDetail resource)
    {
        if (context.User.GetUserId() is not { } userId)
            return;

        var user = await users.GetUserInfoAsync(userId);
        if (user is null) return;

        var manages = SurveysRoles.ManagesEverySurvey(context.User);
        var sees = SurveysRoles.SeesEverySurvey(context.User);
        var madeFor = resource.Editable.MadeForId;
        var closed = resource.Status == SurveyStatus.Closed;

        var allowed = requirement.Operation switch
        {
            SurveyOperation.Edit => manages
                || (resource.Status == SurveyStatus.Draft && await RunsAsync()),
            SurveyOperation.Submit => resource.Status == SurveyStatus.Draft && await RunsAsync(),
            SurveyOperation.ViewResults => sees || (closed && await ReadsResultsAsync()),
            SurveyOperation.ExportResults => manages || (closed && await ReadsResultsAsync()),
            SurveyOperation.ViewSharedResults => closed && resource.Editable.ShareResults,
            SurveyOperation.Preview => sees || await RunsAsync(),
            _ => false,
        };

        if (allowed)
        {
            context.Succeed(requirement);
        }

        Task<bool> RunsAsync() => access.CanRunAsync(user.Id, resource.CreatedByUserId, madeFor);
        Task<bool> ReadsResultsAsync() => access.CanReadResultsAsync(user.Id, resource.CreatedByUserId, madeFor);
    }
}
