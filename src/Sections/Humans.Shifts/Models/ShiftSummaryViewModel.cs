using Humans.Shifts.Services.Dtos;

namespace Humans.Shifts.Models;

/// <summary>Rows arrive sorted by the controller; the view only renders.</summary>
internal sealed record ShiftSummaryViewModel(string EventName, ShiftSummary Summary);
