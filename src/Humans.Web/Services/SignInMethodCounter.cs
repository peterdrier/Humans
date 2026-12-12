using System.Collections.Concurrent;

namespace Humans.Web.Services;

/// <summary>
/// Counts successful provider and email-link sign-ins since startup for <c>/Debug/ClientStats</c>.
/// Repeat sign-ins count separately. Account linking, gate terminal sign-ins and dev logins are excluded.
/// </summary>
public sealed class SignInMethodCounter
{
    private readonly ConcurrentDictionary<string, int> _providers = new(StringComparer.Ordinal);
    private int _signInLink;

    public int SignInLink => Volatile.Read(ref _signInLink);

    public IReadOnlyDictionary<string, int> Providers => new Dictionary<string, int>(_providers, StringComparer.Ordinal);

    public void RecordProvider(string provider) => _providers.AddOrUpdate(provider, 1, (_, count) => count + 1);
    public void RecordSignInLink() => Interlocked.Increment(ref _signInLink);
}
