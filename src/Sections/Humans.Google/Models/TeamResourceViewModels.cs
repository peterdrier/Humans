using Humans.Google.Contracts;
using System.ComponentModel.DataAnnotations;

namespace Humans.Google.Models;

internal sealed class TeamResourcesViewModel
{
    public string TeamName { get; set; } = string.Empty;
    public string TeamSlug { get; set; } = string.Empty;
    public bool CanManage { get; set; }
    public string ServiceAccountEmail { get; set; } = string.Empty;
    public IReadOnlyList<GoogleResourceSnapshot> Resources { get; set; } = [];
}

internal sealed class LinkDriveResourceModel
{
    [Required(ErrorMessage = "Please enter a Google Drive URL.")]
    public string ResourceUrl { get; set; } = string.Empty;

    public DrivePermissionLevel PermissionLevel { get; set; } = DrivePermissionLevel.Contributor;
}

internal sealed class LinkGroupModel
{
    [Required(ErrorMessage = "Please enter a Google Group email address.")]
    [EmailAddress(ErrorMessage = "Please enter a valid email address.")]
    public string GroupEmail { get; set; } = string.Empty;
}
