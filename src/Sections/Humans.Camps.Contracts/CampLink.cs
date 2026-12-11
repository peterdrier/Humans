using JetBrains.Annotations;

namespace Humans.Camps.Contracts;

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
public class CampLink
{
    public string Url { get; set; } = string.Empty;
    public string? Platform { get; set; }
}
