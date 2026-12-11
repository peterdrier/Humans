
namespace Humans.Teams.Tests.Infrastructure;

internal static class CallerExtensions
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
}
