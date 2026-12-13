using Humans.Base.Authorization;
using Microsoft.AspNetCore.Http;

namespace Humans.Testing;

/// <summary>
/// The production caller context over the accessor a test controls, for proving what code running off the request
/// sees. <see cref="FakeCurrentUserContext"/> is for setting a caller directly.
/// </summary>
public sealed class TestCallerContext(IHttpContextAccessor accessor) : ICurrentUserContext, ISystemCallerScope
{
    private readonly CurrentUserContext _inner = new(accessor);

    public Guid? UserId => _inner.UserId;

    public string? SystemName => _inner.SystemName;

    public Guid RequireUserId() => _inner.RequireUserId();

    public IDisposable Enter(string name) => _inner.Enter(name);
}
