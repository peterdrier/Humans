using Humans.Base.Models;
using Humans.Tickets.Services.Dtos;

namespace Humans.Tickets.Models;

internal sealed class TicketDashboardViewModel
{
    public TicketDashboardStats Stats { get; init; } = new();
    public int TotalCapacity { get; set; }
    public string? BreakEvenDetail { get; set; }
    public int TicketsRemaining { get; set; }
    public int BreakEvenTarget { get; set; }
    public string Currency { get; set; } = "EUR";
    public bool IsConfigured { get; set; }
}

internal sealed class TicketOrdersViewModel() : PagedListViewModel(25)
{
    public List<OrderRow> Orders { get; set; } = [];
    public string? Search { get; set; }
    public string SortBy { get; set; } = "date";
    public bool SortDesc { get; set; } = true;
    public string? FilterPaymentStatus { get; set; }
    public string? FilterTicketType { get; set; }
    public bool? FilterMatched { get; set; }
    public List<string> AvailableTicketTypes { get; set; } = [];
}

internal sealed class TicketAttendeesViewModel() : PagedListViewModel(25)
{
    public List<AttendeeRow> Attendees { get; set; } = [];
    public string? Search { get; set; }
    public string SortBy { get; set; } = "name";
    public bool SortDesc { get; set; }
    public string? FilterTicketType { get; set; }
    public string? FilterStatus { get; set; }
    public bool? FilterMatched { get; set; }
    public string? FilterOrderId { get; set; }
    public bool FilterMultipleTickets { get; set; }
    public List<string> AvailableTicketTypes { get; set; } = [];
}

internal sealed class TicketCodeTrackingViewModel
{
    public CodeTrackingData Data { get; init; } = new();
    public List<CampaignCodeSummaryDto> Campaigns { get; set; } = [];
    public string? Search { get; set; }
}

internal sealed class WhoHasntBoughtViewModel() : PagedListViewModel(25)
{
    public List<WhoHasntBoughtRowDto> Humans { get; set; } = [];
    public string? Search { get; set; }
    public string? FilterTeam { get; set; }
    public string? FilterTier { get; set; }
    public string? FilterTicketStatus { get; set; } // "bought", "not_bought", or null (all)
    public List<string> AvailableTeams { get; set; } = [];
}

internal sealed class ParticipationBackfillViewModel
{
    public Guid EventSettingsId { get; set; }
    public string? CsvData { get; set; }

    [Microsoft.AspNetCore.Mvc.ModelBinding.BindNever]
    public IReadOnlyList<Humans.Settings.Contracts.EventSettingsInfo> Events { get; set; } = [];

    public bool Confirmed { get; set; }

    [Microsoft.AspNetCore.Mvc.ModelBinding.BindNever]
    public bool IsPreview { get; set; }

    [Microsoft.AspNetCore.Mvc.ModelBinding.BindNever]
    public int PreviewCount { get; set; }
}
