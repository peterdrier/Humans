using Humans.Tickets.Services.Dtos;

namespace Humans.Tickets.Models;

internal sealed record ContactImportPreviewViewModel(
    AttendeeImportPlan Plan,
    IReadOnlyList<AttendeeImportDecision> Rows);
