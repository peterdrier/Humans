using Microsoft.AspNetCore.Mvc.ModelBinding;
using System.ComponentModel.DataAnnotations;
using NodaTime;

namespace Humans.Events.Models;

internal sealed class CampEventFormViewModel : EventProposalFormViewModel
{
    public string CampName { get; set; } = string.Empty;
    public string CampSlug { get; set; } = string.Empty;

    [Required(ErrorMessage = "Validation_Required")]
    [Range(15, 480, ErrorMessage = "Validation_Range")]
    [Display(Name = "Duration (minutes)")]
    [BindRequired]
    public int DurationMinutes { get; set; } = 60;

    [Required(ErrorMessage = "Validation_Required")]
    [Range(1, 100, ErrorMessage = "Validation_Range")]
    [Display(Name = "Priority Rank")]
    public int? PriorityRank { get; set; }
}

internal sealed class EventDayOptionViewModel
{
    public int DayOffset { get; set; }
    public string Label { get; set; } = string.Empty;
    public LocalDate Date { get; set; }
}
