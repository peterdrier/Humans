namespace Humans.Base.Authorization;

/// <summary>
/// Runs the current async flow as a named system caller until disposed. Entered only by off-request runners; a
/// person's identity can never be installed from code.
/// </summary>
public interface ISystemCallerScope
{
    IDisposable Enter(string name);
}
