using System.ComponentModel.DataAnnotations;
using Humans.Consent.Services;
using Humans.Teams.Contracts;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using NodaTime;

namespace Humans.Consent.Models;

internal sealed class LegalDocumentListViewModel
{
    public List<AdminLegalDocumentListItem> Documents { get; set; } = [];
    public List<TeamInfo> Teams { get; set; } = [];
    public Guid? FilterTeamId { get; set; }
}

internal sealed class LegalDocumentEditViewModel
{
    public Guid? Id { get; set; }

    [Required]
    [MaxLength(256)]
    public string Name { get; set; } = string.Empty;

    [Required]
    public Guid TeamId { get; set; }

    [BindRequired]
    public bool IsRequired { get; set; } = true;
    [BindRequired]
    public bool IsActive { get; set; } = true;

    [Range(1, 365)]
    [BindRequired]
    public int GracePeriodDays { get; set; } = 7;

    [MaxLength(512)]
    public string? GitHubFolderPath { get; set; }

    public List<TeamInfo> Teams { get; set; } = [];

    public string? CurrentVersion { get; set; }
    public Instant? LastSyncedAt { get; set; }
    public int VersionCount { get; set; }
    public List<AdminLegalDocumentVersionDetail> Versions { get; set; } = [];
}

/// <summary>A legal document's admin states, shown as badges.</summary>
internal enum LegalDocumentFlag
{
    Required,
    Optional,
    ReConsent,
    Active,
    Archived,
}
