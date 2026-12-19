namespace Humans.Testing;

/// <summary>
/// The signed-in account a controller or handler resolves before acting: still current, merged into a
/// survivor, or gone.
/// </summary>
public enum AccountScenario
{
    Current,
    Merged,
    Missing,
}
