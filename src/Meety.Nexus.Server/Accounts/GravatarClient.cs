using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Accounts;

/// <param name="File"><c>null</c> if there is none.</param>
/// <param name="Reached"><c>false</c>: it is not known whether there is one.</param>
public sealed record GravatarAnswer(PictureFile? File, bool Reached);

/// <summary>Asks gravatar.com for the picture of one address, only when its owner wants it. The address itself never
/// leaves the server, only its hash, as Gravatar wants it.</summary>
public sealed partial class GravatarClient : IDisposable
{
    internal static readonly Uri Host = new("https://gravatar.com");

    private const int MaxBytes = 1024 * 1024;

    private readonly HttpClient _http;
    private readonly ILogger<GravatarClient> _logger;

    public GravatarClient(IOptions<PictureOptions> options, ILogger<GravatarClient> logger)
        : this(options, logger, new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
    {
    }

    internal GravatarClient(IOptions<PictureOptions> options, ILogger<GravatarClient> logger, HttpMessageHandler handler)
    {
        IsOn = options.Value.Gravatar;
        _logger = logger;
        _http = new HttpClient(handler) { BaseAddress = Host, Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = MaxBytes };
    }

    public bool IsOn { get; }

    /// <param name="email">A confirmed address.</param>
    /// <param name="cancellationToken">Ends the request.</param>
    public async Task<GravatarAnswer> FindAsync(string email, CancellationToken cancellationToken)
    {
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(EmailAddresses.Key(email))));
        try
        {
            // Only pictures for everybody, and no invented one if there is none.
            using HttpResponseMessage answer = await _http.GetAsync(new Uri($"/avatar/{hash}?s=256&d=404&r=g", UriKind.Relative), cancellationToken).ConfigureAwait(false);
            if (answer.StatusCode is HttpStatusCode.OK)
            {
                byte[] content = await answer.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
                return new GravatarAnswer(PictureFormat.Of(content) is { } type ? new PictureFile(type, content) : null, true);
            }

            if (answer.StatusCode is HttpStatusCode.NotFound)
            {
                return new GravatarAnswer(null, true);
            }

            NoAnswer(_logger, $"status {(int)answer.StatusCode}");
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            NoAnswer(_logger, exception.GetType().Name);
        }

        return new GravatarAnswer(null, false);
    }

    public void Dispose() => _http.Dispose();

    [LoggerMessage(EventId = 2007, Level = LogLevel.Warning, Message = "Gravatar gives no usable answer: {Reason}")]
    private static partial void NoAnswer(ILogger logger, string reason);
}
