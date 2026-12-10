namespace Humans.Surveys.Contracts;

/// <summary>
/// What a person may do on a survey made for a work group. Declared by Surveys' <c>Section</c> on the
/// <see cref="WorkgroupKind"/> owner kind; Workgroups says who holds them.
/// </summary>
public static class SurveysPermissions
{
    /// <summary>Make, edit, submit and preview the group's surveys. Every member of the group holds it.</summary>
    public const string Run = "Surveys.Run";

    /// <summary>Read the group's survey results with names, and download them, once a survey closes. Coordinators hold it.</summary>
    public const string Results = "Surveys.Results";

    /// <summary>
    /// The work group owner kind. Workgroups registers it; Surveys cannot reference Workgroups (Workgroups references
    /// Surveys), so the name is written here and a test keeps the two equal.
    /// </summary>
    public const string WorkgroupKind = "Workgroup";
}
