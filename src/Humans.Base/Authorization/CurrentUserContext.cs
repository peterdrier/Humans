using Humans.Base.Extensions;

namespace Humans.Base.Authorization;

/// <summary>
/// A singleton: the person comes from ASP.NET authentication on the current request, the system name from an
/// <see cref="AsyncLocal{T}"/> that follows only the flow that entered it.
/// </summary>
internal sealed class CurrentUserContext(IHttpContextAccessor httpContextAccessor) : ICurrentUserContext, ISystemCallerScope
{
    private readonly AsyncLocal<string?> _systemName = new();

    public Guid? UserId
    {
        get
        {
            if (_systemName.Value is not null)
                return null;

            var user = httpContextAccessor.HttpContext?.User;
            return user?.Identity?.IsAuthenticated == true ? user.GetUserId() : null;
        }
    }

    public string? SystemName => _systemName.Value;

    public Guid RequireUserId() => UserId ?? throw new AccessDeniedException();

    public IDisposable Enter(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var outer = _systemName.Value;
        _systemName.Value = name;
        return new Exit(this, outer);
    }

    private sealed class Exit(CurrentUserContext context, string? outer) : IDisposable
    {
        public void Dispose() => context._systemName.Value = outer;
    }
}
