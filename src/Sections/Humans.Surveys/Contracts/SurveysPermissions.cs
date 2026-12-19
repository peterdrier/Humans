namespace Humans.Surveys.Contracts;

/// <summary>
/// What a person may do on a survey made for a work group. Declared by Surveys' <c>Section</c> on the
/// <see cref="WorkgroupKind"/> owner kind; Workgroups says who holds them.
/// </summary>
public static class SurveysPermissions
{
    /// <summary>
    /// Make, edit and submit the group's surveys, and download their results once a survey closes. The group's
    /// coordinators hold it. Includes <see cref="View"/>.
    /// </summary>
    public const string Manage = "Surveys.Manage";

    /// <summary>
    /// See the group's surveys, and read their results with names once a survey closes. Every member of the group
    /// holds it.
    /// </summary>
    public const string View = "Surveys.View";

    /// <summary>
    /// The work group owner kind. Workgroups registers it; Surveys cannot reference Workgroups (Workgroups references
    /// Surveys), so the name is written here and a test keeps the two equal.
    /// </summary>
    public const string WorkgroupKind = "Workgroup";
}
