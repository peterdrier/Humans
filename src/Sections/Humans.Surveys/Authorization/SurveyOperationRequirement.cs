using Microsoft.AspNetCore.Authorization;

namespace Humans.Surveys.Authorization;

internal enum SurveyOperation
{
    /// <summary>
    /// Surveys Admin/Admin may edit any survey; who runs it may edit it while Draft. A survey made for a work group is
    /// run by the group's coordinators, one made for no group by its maker.
    /// </summary>
    Edit,

    /// <summary>Draft → PendingApproval, by who runs the survey.</summary>
    Submit,

    /// <summary>
    /// Surveys Admin, Board and Admin see every survey's results; the group's members (or the maker of a no-group
    /// survey) see them once it closes.
    /// </summary>
    ViewResults,

    /// <summary>The CSV and JSON downloads: Surveys Admin/Admin for any survey, whoever runs it once closed.</summary>
    ExportResults,

    /// <summary>The shared summary (counts only) of a closed survey that shares its results: anyone with app access.</summary>
    ViewSharedResults,

    /// <summary>
    /// Rehearsal, including sending the invitation to yourself. Surveys Admin, Board and Admin may rehearse any survey;
    /// anyone else only one they see: their work group's, or their own.
    /// </summary>
    Preview,
}

internal sealed class SurveyOperationRequirement(SurveyOperation operation) : IAuthorizationRequirement
{
    public SurveyOperation Operation { get; } = operation;
}
