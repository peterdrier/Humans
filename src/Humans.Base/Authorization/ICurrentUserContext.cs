namespace Humans.Base.Authorization;

/// <summary>Who is calling: read from the request or the system scope, never passed in.</summary>
public interface ICurrentUserContext
{
    /// <summary>The signed-in person, else null. Null inside a system scope: the system is the caller there.</summary>
    Guid? UserId { get; }

    /// <summary>The job, start-up task or verified webhook when running as a system caller, else null.</summary>
    string? SystemName { get; }

    /// <summary>The signed-in person, or <see cref="AccessDeniedException"/> when there is none.</summary>
    Guid RequireUserId();
}
