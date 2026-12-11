using Humans.Base.Attributes;
using Humans.Base.Interfaces;
using JetBrains.Annotations;

namespace Humans.Tickets.Contracts;

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
public sealed record TicketsBuyBannerArgs(Guid UserId);

/// <summary>
/// A banner another section shows on the buy page above the sales, such as a way to unlock a cheaper price. The
/// component decides for itself whether to render; having no contributor is fine.
/// </summary>
public interface ITicketsBuyBanner : ISectionContribution
{
    [ViewComponentSlot(typeof(TicketsBuyBannerArgs))]
    Type Banner { get; }
}
