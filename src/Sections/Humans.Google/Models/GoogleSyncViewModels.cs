using Humans.Google.Services;
using Humans.Google.Domain;
using Humans.Base.Enums;

namespace Humans.Google.Models;

/// <summary>Exactly one predicate is set; the view component does the read.</summary>
internal sealed record SyncAuditViewModel(
    string Title,
    string? BackUrl,
    string? BackLabel,
    Guid? ResourceId,
    Guid? UserId,
    string? ResourceError = null);

internal sealed record ActivityLogViewModel(
    NodaTime.LocalDate? From,
    NodaTime.LocalDate? To,
    GoogleSyncLogAction? Action,
    GoogleSyncSource? Source,
    bool? Success,
    string? Resource,
    IReadOnlyList<GoogleSyncLogView> Entries);
