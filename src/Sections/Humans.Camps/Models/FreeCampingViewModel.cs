namespace Humans.Camps.Models;

internal sealed record FreeCampingViewModel(
    FreeCampingResources? Resources,
    IReadOnlyList<Guid>? Campers,
    bool CanDeclare);
