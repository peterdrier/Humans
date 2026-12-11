using Humans.Governance.Services.Dtos;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Humans.Governance.Contracts;
using Humans.Governance.Domain;
using NodaTime;

namespace Humans.Governance.Models;

internal sealed class BoardVotingDashboardViewModel
{
    public List<BoardVotingApplicationViewModel> Applications { get; set; } = [];
    public List<Guid> BoardMembers { get; set; } = [];
}

internal sealed class BoardVotingApplicationViewModel
{
    public Guid ApplicationId { get; set; }
    public Guid UserId { get; set; }
    public MembershipTier MembershipTier { get; set; }
    public Instant SubmittedAt { get; set; }
    public Dictionary<Guid, BoardVoteRow> VotesByBoardMember { get; set; } = new();
}

internal sealed class BoardVotingDetailViewModel
{
    public Guid ApplicationId { get; set; }
    public Guid UserId { get; set; }
    public string FirstName { get; set; } = string.Empty;
    public string LastName { get; set; } = string.Empty;
    public MembershipTier MembershipTier { get; set; }
    public string ApplicationMotivation { get; set; } = string.Empty;
    public string? AdditionalInfo { get; set; }
    public string? SignificantContribution { get; set; }
    public string? RoleUnderstanding { get; set; }
    public Instant SubmittedAt { get; set; }
    public List<BoardVoteRow> Votes { get; set; } = [];
    public VoteChoice? CurrentUserVote { get; set; }
    public string? CurrentUserNote { get; set; }
    public bool CanFinalize { get; set; }
}

[UsedImplicitly(ImplicitUseKindFlags.Assign, ImplicitUseTargetFlags.WithMembers)]
internal sealed class BoardVotingFinalizeModel
{
    public Guid ApplicationId { get; set; }
    [BindRequired]
    public bool Approved { get; set; }
    public string? BoardMeetingDate { get; set; }
    public string? DecisionNote { get; set; }
}
