namespace Humans.MailingList.Models;

/// <summary>Total accounts, with tickets, with profiles, both, or neither.</summary>
internal sealed class AudienceSegmentationViewModel
{
    public int TotalAccounts { get; set; }
    public int WithTicket { get; set; }
    public int WithProfile { get; set; }
    public int WithBoth { get; set; }
    public int WithNeither { get; set; }

    public List<int> AvailableYears { get; set; } = [];

    /// <summary>Null for all time.</summary>
    public int? SelectedYear { get; set; }
}
