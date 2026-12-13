using Humans.Governance.Domain;
using Humans.Governance.Contracts;
using Humans.Base.Models;
using NodaTime;

namespace Humans.Governance.Models;

internal sealed class AdminApplicationListViewModel : PagedListViewModel
{
    public List<AdminApplicationViewModel> Applications { get; set; } = [];
    public string? StatusFilter { get; set; }
    public string? TierFilter { get; set; }
    public Guid? UserIdFilter { get; set; }
}

internal sealed class AdminApplicationViewModel
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string UserEmail { get; set; } = string.Empty;
    public ApplicationStatus Status { get; set; }
    public string StatusBadgeClass { get; set; } = "bg-secondary";
    public Instant SubmittedAt { get; set; }
    public string MotivationPreview { get; set; } = string.Empty;
    public MembershipTier MembershipTier { get; set; }
}

internal sealed class AdminApplicationDetailViewModel : ApplicationDetailViewModelBase
{
    public Guid UserId { get; set; }
    public string UserEmail { get; set; } = string.Empty;
    public string? Language { get; set; }
    public bool CanApproveReject { get; set; }
}
