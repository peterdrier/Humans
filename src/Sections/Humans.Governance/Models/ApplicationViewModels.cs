using Humans.Governance.Domain;
using Humans.Governance.Contracts;
using Humans.Governance.Services.Dtos;
using NodaTime;

namespace Humans.Governance.Models;

internal sealed class ApplicationIndexViewModel
{
    public IReadOnlyList<UserApplicationSnapshot> Applications { get; set; } = [];
    public bool CanSubmitNew { get; set; }
    public bool IsApprovedColaborador { get; set; }
}

internal abstract class ApplicationDetailViewModelBase
{
    public Guid Id { get; set; }
    public ApplicationStatus Status { get; set; }
    public string Motivation { get; set; } = string.Empty;
    public string? AdditionalInfo { get; set; }
    public string? SignificantContribution { get; set; }
    public string? RoleUnderstanding { get; set; }
    public AsociadoCriteria? AsociadoCriteria { get; set; }
    public MembershipTier MembershipTier { get; set; }
    public Instant SubmittedAt { get; set; }
    public Guid? ReviewedByUserId { get; set; }
    public string? DecisionNote { get; set; }
    public IReadOnlyList<ApplicationStateHistoryDto> History { get; set; } = [];
}

internal sealed class ApplicationDetailViewModel : ApplicationDetailViewModelBase
{
    public Instant? ResolvedAt { get; set; }
    public bool CanWithdraw { get; set; }
}

internal sealed class ApplicationCreateViewModel
{
    public MembershipTier MembershipTier { get; set; } = MembershipTier.Colaborador;

    public string? Motivation { get; set; } = string.Empty;

    public string? AdditionalInfo { get; set; }

    public string? SignificantContribution { get; set; }

    public string? RoleUnderstanding { get; set; }

    public List<AsociadoCriteria> AsociadoCriteria { get; set; } = [];

    public bool ConfirmAccuracy { get; set; }
}
