
namespace Humans.Testing;

public static class CallerExtensions
{
    /// <summary>Signs <paramref name="userId"/> in before the call; null means nobody is signed in.</summary>
    public static T As<T>(this T service, FakeCurrentUserContext caller, Guid? userId)
    {
        if (userId is { } id)
            caller.AsUser(id);
        else
            caller.AsNobody();
        return service;
    }

    /// <summary>Runs the call as a system job.</summary>
    public static T AsSystem<T>(this T service, FakeCurrentUserContext caller, string name = "TestJob")
    {
        caller.AsSystem(name);
        return service;
    }
}
