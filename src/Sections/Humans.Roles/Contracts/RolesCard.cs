using Humans.Base.Attributes;
using Humans.Base.Authorization;
using Humans.Roles.ViewComponents;
using JetBrains.Annotations;

namespace Humans.Roles.Contracts;

/// <summary>An owner's roles card, for the owner's own page. Renders nothing when there is nothing to see or manage.</summary>
public static class RolesCard
{
    [ViewComponentSlot(typeof(RolesCardArgs))]
    public static Type Component => typeof(RolesCardViewComponent);
}

/// <summary>The viewer is signed in.</summary>
[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
public sealed record RolesCardArgs(Owner Owner);
