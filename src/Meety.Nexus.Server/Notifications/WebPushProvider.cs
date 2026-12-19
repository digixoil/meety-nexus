using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meety.Nexus.Server.Hosting;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Notifications;

/// <summary>Web Push (RFC 8030) with VAPID (RFC 8292). Every wake is empty, so nothing needs to be encrypted
/// for the browser and the push service learns nothing but the time. The browser shows a notification and
/// the page asks Nexus what has happened.</summary>
public sealed class WebPushProvider : INotificationProvider, IDisposable
{
    public const string ProviderId = "web-push";

    private const int MaxEndpointLength = 2_048;
    private static readonly TimeSpan TokenLife = TimeSpan.FromHours(12);
    private static readonly TimeSpan TokenRenewal = TimeSpan.FromHours(1);

    private readonly WebPushOptions _options;
    private readonly ECDsa _key;
    private readonly string _publicKey;
    private readonly string _subject;
    private readonly TimeProvider _time;
    private readonly HttpClient _client;
    private readonly Dictionary<string, (string Token, DateTimeOffset Expires)> _tokens = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    public WebPushProvider(IOptions<WebPushOptions> options, PublicAddress address, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(address);
        _options = options.Value;
        _key = WebPushOptions.ReadKey(_options.PrivateKey) ?? throw new InvalidOperationException("Web Push has no valid key.");
        ECPoint point = _key.ExportParameters(false).Q;
        _publicKey = Base64Url([0x04, .. point.X ?? [], .. point.Y ?? []]);
        _subject = _options.Subject.Length > 0 ? _options.Subject : address.Origin;
        _time = time;
        _client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = _options.AllowLocal ? null : ConnectPubliclyAsync,
        })
        { Timeout = TimeSpan.FromSeconds(10) };
        ClientOptions = new Dictionary<string, string>(StringComparer.Ordinal) { ["applicationServerKey"] = _publicKey };
    }

    public string Id => ProviderId;

    public int Format => 1;

    public IReadOnlyDictionary<string, string> ClientOptions { get; }

    /// <summary>Takes a <c>PushSubscription</c> as the browser gives it and keeps only its endpoint: an empty
    /// wake needs no keys.</summary>
    public ProviderRegistration? Read(JsonElement registration) =>
        registration.ValueKind == JsonValueKind.Object && registration.TryGetProperty("endpoint", out JsonElement value)
            && value.ValueKind == JsonValueKind.String && value.GetString() is { } endpoint && Allowed(endpoint) is not null
            ? new ProviderRegistration(JsonSerializer.Serialize(new Stored(endpoint)), endpoint)
            : null;

    public async Task<Delivery> SendAsync(string registration, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        if (JsonSerializer.Deserialize<Stored>(registration)?.Endpoint is not { } endpoint || Allowed(endpoint) is not { } uri)
        {
            return new Delivery(DeliveryOutcome.Gone); // For example a push service that may no longer be used.
        }

        using HttpRequestMessage request = new(HttpMethod.Post, uri);
        request.Content = new ByteArrayContent([]);
        request.Headers.Add("TTL", ((int)Math.Max(1, timeToLive.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture));
        request.Headers.Add("Urgency", "high");
        request.Headers.TryAddWithoutValidation("Authorization", $"vapid t={Token(uri)}, k={_publicKey}");
        using HttpResponseMessage response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        int status = (int)response.StatusCode;
        string reason = $"{uri.IdnHost} answered {status}";
        // A refusal concerns this subscription only: one bad request or one service must not stop the others.
        // 403 also: the browser registers again with the current key.
        return status switch
        {
            >= 200 and < 300 => Delivery.Accepted,
            404 or 410 => new Delivery(DeliveryOutcome.Gone),
            429 or >= 500 => new Delivery(DeliveryOutcome.Retry, RetryAfter(response), reason),
            _ => new Delivery(DeliveryOutcome.Failed, Reason: reason),
        };
    }

    public void Dispose()
    {
        _client.Dispose();
        _key.Dispose();
    }

    /// <summary>For tests: the token that the push service checks.</summary>
    internal string Token(Uri endpoint)
    {
        string audience = endpoint.GetLeftPart(UriPartial.Authority);
        DateTimeOffset now = _time.GetUtcNow();
        lock (_lock)
        {
            if (_tokens.TryGetValue(audience, out var known) && known.Expires - now > TokenRenewal)
            {
                return known.Token;
            }

            DateTimeOffset expires = now + TokenLife;
            string header = Base64Url("""{"typ":"JWT","alg":"ES256"}"""u8);
            string claims = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
            {
                ["aud"] = audience,
                ["exp"] = expires.ToUnixTimeSeconds(),
                ["sub"] = _subject,
            }));
            string signed = $"{header}.{claims}";
            string token = $"{signed}.{Base64Url(_key.SignData(Encoding.ASCII.GetBytes(signed), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))}";
            _tokens[audience] = (token, expires);
            return token;
        }
    }

    /// <returns><c>null</c> unless it is an https address of an allowed push service.</returns>
    internal Uri? Allowed(string endpoint)
    {
        if (endpoint.Length > MaxEndpointLength || !Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? uri)
            || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0)
        {
            return null;
        }

        if (_options.AllowLocal)
        {
            return uri.Scheme is "https" or "http" ? uri : null;
        }

        return uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.HostNameType == UriHostNameType.Dns
            && _options.AllowedHosts.Any(host => Matches(host, uri.IdnHost)) ? uri : null;
    }

    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = address.GetAddressBytes();
            return !(b[0] is 0 or 10 or 127 || b[0] >= 224 || (b[0] == 169 && b[1] == 254) || (b[0] == 172 && b[1] >= 16 && b[1] < 32)
                || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && b[1] >= 64 && b[1] < 128));
        }

        return address.AddressFamily == AddressFamily.InterNetworkV6 && !IPAddress.IsLoopback(address) && !address.Equals(IPAddress.IPv6None)
            && !address.IsIPv6LinkLocal && !address.IsIPv6SiteLocal && !address.IsIPv6UniqueLocal && !address.IsIPv6Multicast;
    }

    private static bool Matches(string allowed, string host) =>
        allowed.StartsWith("*.", StringComparison.Ordinal)
            ? host.EndsWith(allowed[1..], StringComparison.OrdinalIgnoreCase) && host.Length > allowed.Length - 1
            : string.Equals(allowed, host, StringComparison.OrdinalIgnoreCase);

    /// <summary>A name of an allowed push service could still point into the own network.</summary>
    private static async ValueTask<Stream> ConnectPubliclyAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        IPAddress[] addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, cancellationToken).ConfigureAwait(false);
        IPAddress[] usable = [.. addresses.Where(IsPublic)];
        if (usable.Length == 0)
        {
            throw new HttpRequestException($"{context.DnsEndPoint.Host} has no public address.");
        }

        Socket socket = new(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(usable, context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private TimeSpan? RetryAfter(HttpResponseMessage response) =>
        response.Headers.RetryAfter is { } after ? after.Delta ?? (after.Date is { } date ? date - _time.GetUtcNow() : null) : null;

    private static string Base64Url(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed record Stored(string Endpoint);
}
