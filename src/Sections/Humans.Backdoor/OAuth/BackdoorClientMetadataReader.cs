using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace Humans.Backdoor.OAuth;

/// <summary>
/// Reads a client's metadata document (CIMD): the app's client id is an https address, and the document there lists
/// the return addresses Humans may send a sign-in back to. Only public addresses are fetched, small and quickly, and a
/// good document is kept an hour.
/// </summary>
internal sealed class BackdoorClientMetadataReader(IHttpClientFactory httpClients, IMemoryCache cache, ILogger<BackdoorClientMetadataReader> logger)
{
    internal const string HttpClientName = "BackdoorClientMetadata";
    private const int MaxBytes = 16 * 1024;
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan KeepFor = TimeSpan.FromHours(1);

    public async Task<BackdoorOAuthClient?> FindAsync(string? clientId, CancellationToken ct = default)
    {
        if (BackdoorOAuthClients.Find(clientId) is { } known) return known;
        if (!IsMetadataAddress(clientId, out var address)) return null;
        if (cache.TryGetValue(CacheKey(clientId!), out BackdoorOAuthClient? cached)) return cached;

        // One deadline for headers and body: the client's own timeout stops at the headers.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(Deadline);
        ct = deadline.Token;
        try
        {
            using var response = await httpClients.CreateClient(HttpClientName)
                .GetAsync(address, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxBytes)
            {
                logger.LogWarning("Client metadata {ClientId} answered {Status}", clientId, (int)response.StatusCode);
                return null;
            }

            await using var body = await response.Content.ReadAsStreamAsync(ct);
            var buffer = new byte[MaxBytes + 1];
            var read = await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
            if (read > MaxBytes)
            {
                logger.LogWarning("Client metadata {ClientId} is over {MaxBytes} bytes", clientId, MaxBytes);
                return null;
            }

            var client = Parse(clientId!, buffer.AsSpan(0, read));
            if (client is null)
                logger.LogWarning("Client metadata {ClientId} is not a valid public-client document", clientId);
            else
                cache.Set(CacheKey(clientId!), client, KeepFor);
            return client;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning(ex, "Client metadata {ClientId} could not be read", clientId);
            return null;
        }
    }

    /// <summary>
    /// An https address with a path, no port, no fragment, no user: the shape the CIMD draft requires. No longer than
    /// the stored client id column, so an approval can always be saved.
    /// </summary>
    internal static bool IsMetadataAddress(string? clientId, out Uri address)
    {
        address = null!;
        if (clientId is not { Length: <= BackdoorOAuthClients.MaxClientIdLength }) return false;
        if (!Uri.TryCreate(clientId, UriKind.Absolute, out var uri)) return false;
        address = uri;
        return string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal) && uri.IsDefaultPort && uri.AbsolutePath.Length > 1
            && string.IsNullOrEmpty(uri.Fragment) && string.IsNullOrEmpty(uri.UserInfo)
            && !uri.IsLoopback && uri.HostNameType == UriHostNameType.Dns;
    }

    /// <summary>
    /// The client a document describes, or null when it names another address, lists no return address, or wants to
    /// authenticate with a secret Humans never holds.
    /// </summary>
    internal static BackdoorOAuthClient? Parse(string clientId, ReadOnlySpan<byte> json)
    {
        using var doc = JsonDocument.Parse(json.ToArray());
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) return null;
        if (!root.TryGetProperty("client_id", out var id) || !string.Equals(id.GetString(), clientId, StringComparison.Ordinal)) return null;
        if (root.TryGetProperty("token_endpoint_auth_method", out var method) && !string.Equals(method.GetString(), "none", StringComparison.Ordinal)) return null;
        if (!root.TryGetProperty("redirect_uris", out var uris) || uris.ValueKind != JsonValueKind.Array) return null;

        var redirects = uris.EnumerateArray()
            .Select(u => u.GetString())
            .Where(u => Uri.TryCreate(u, UriKind.Absolute, out var r)
                && (string.Equals(r.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal) || (string.Equals(r.Scheme, Uri.UriSchemeHttp, StringComparison.Ordinal) && r.IsLoopback)))
            .Select(u => u!)
            .ToList();
        return redirects.Count == 0 ? null : new BackdoorOAuthClient(clientId, BackdoorOAuthClients.DisplayName(clientId), redirects);
    }

    /// <summary>
    /// Connects only to a public address, checked on the address actually dialled, so a name that resolves to this
    /// server's own network is never fetched.
    /// </summary>
    internal static async ValueTask<Stream> ConnectPublicAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct);
        var target = addresses.FirstOrDefault(IsPublic)
            ?? throw new HttpRequestException($"{context.DnsEndPoint.Host} has no public address.");
        var socket = new Socket(target.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(target, context.DnsEndPoint.Port), ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal
            || address.IsIPv6UniqueLocal || address.IsIPv6Multicast || address.Equals(IPAddress.IPv6None)
            || address.Equals(IPAddress.IPv6Any))
            return false;
        if (address.AddressFamily != AddressFamily.InterNetwork) return true;

        var b = address.GetAddressBytes();
        return b[0] switch
        {
            0 or 10 or 127 => false,
            100 => b[1] is < 64 or > 127,
            169 => b[1] != 254,
            172 => b[1] is < 16 or > 31,
            192 => !(b[1] == 168 || (b[1] == 0 && b[2] is 0 or 2)),
            >= 224 => false,
            _ => true,
        };
    }

    internal static string CacheKey(string clientId) => "backdoor-cimd:" + clientId;
}
