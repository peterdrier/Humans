namespace Humans.Shifts;

/// <summary>
/// The .resx files sit beside this file, so it must stay in <c>namespace Humans.Shifts</c>: the manifest name comes
/// from this file's namespace, and any other makes every string fall back to its key. Public because the boot
/// localization check finds markers through <c>GetExportedTypes()</c>.
/// </summary>
/// <remarks>
/// The phase labels rendered by Teams (<c>Shifts_SetUp</c>, <c>Shifts_Event</c>, <c>Shifts_Strike</c>) stay in
/// SharedResource: Teams cannot bind this set, since Shifts references Teams. Onboarding references Shifts
/// and binds this set for its shift filter and empty-state copy.
/// Controllers never use SharedResource.
/// </remarks>
public class ShiftsResource;
