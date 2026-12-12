namespace Humans.Containers.Contracts;

public sealed record ContainerAuthorizationTarget(Guid? CampId)
{
    /// <summary>Placement event; null uses the active event.</summary>
    public Guid? EventSettingsId { get; init; }

    public static ContainerAuthorizationTarget For(ContainerDto container, Guid? eventSettingsId = null) =>
        new(container.CampId) { EventSettingsId = eventSettingsId };
}
