using Humans.Base.Authorization;

namespace Humans.Testing;

/// <summary>The caller a test sets: a person, the system, or nobody (the default).</summary>
public sealed class FakeCurrentUserContext : ICurrentUserContext
{
    public Guid? UserId { get; private set; }

    public string? SystemName { get; private set; }

    public Guid RequireUserId() => UserId ?? throw new AccessDeniedException();

    public FakeCurrentUserContext AsUser(Guid userId) => Set(userId, null);

    public FakeCurrentUserContext AsSystem(string name) => Set(null, name);

    public FakeCurrentUserContext AsNobody() => Set(null, null);

    private FakeCurrentUserContext Set(Guid? userId, string? systemName)
    {
        UserId = userId;
        SystemName = systemName;
        return this;
    }
}
