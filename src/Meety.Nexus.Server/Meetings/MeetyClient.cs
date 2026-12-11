using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Meety.Nexus.Server.Storage;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Meetings;

/// <summary>What became of the request for a meeting: a link, or the reason why there is none.</summary>
public sealed record MeetingAnswer(string? Link, CallFailure? Failure);

/// <summary>Asks Meety for meetings, with nothing but its published integration API.</summary>
public sealed partial class MeetyClient : IDisposable
{
    private const string ServerBusy = "urn:meety:server-busy";
    private const string CapacityReached = "urn:meety:capacity-reached";

    /// <summary>Slightly longer than Meety itself waits for LiveKit.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan BusyPause = TimeSpan.FromSeconds(2);
    private static readonly MeetingAnswer Unavailable = new(null, CallFailure.Unavailable);

    private readonly HttpClient _http;
    private readonly Uri _meety;
    private readonly TimeProvider _time;
    private readonly ILogger<MeetyClient> _logger;

    public MeetyClient(IOptions<MeetyOptions> options, TimeProvider time, ILogger<MeetyClient> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _meety = options.Value.PublicAddress;
        _time = time;
        _logger = logger;
#pragma warning disable CA2000 // The client disposes it.
        SocketsHttpHandler handler = new()
        {
            AllowAutoRedirect = false, // The key goes to Meety and nowhere else.
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        };
#pragma warning restore CA2000
        _http = new HttpClient(handler)
        {
            BaseAddress = options.Value.ApiAddress,
            Timeout = Timeout.InfiniteTimeSpan, // Each request has its own limit.
            MaxResponseContentBufferSize = 64 * 1024,
        };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.Value.ApiKey);
    }

    /// <summary>Creates one meeting. Only an answer that says "not started" is repeated, once:
    /// otherwise a second meeting could stay behind.</summary>
    /// <param name="type">Both people have agreed to it: one by calling, the other by accepting.</param>
    /// <param name="deadline">There is no waiting beyond it.</param>
    /// <param name="stopping">Ends the request and the waiting.</param>
    public async Task<MeetingAnswer> CreateAsync(CallType type, DateTimeOffset deadline, CancellationToken stopping)
    {
        for (bool first = true; ; first = false)
        {
            (MeetingAnswer? answer, TimeSpan pause) = await AskAsync(type, deadline, stopping).ConfigureAwait(false);
            if (answer is not null)
            {
                return answer;
            }

            if (!first || _time.GetUtcNow() + pause >= deadline)
            {
                StillBusy(_logger);
                return Unavailable;
            }

            await Task.Delay(pause, stopping).ConfigureAwait(false);
        }
    }

    public void Dispose() => _http.Dispose();

    /// <returns>No answer if Meety asks to come back after the pause.</returns>
    private async Task<(MeetingAnswer? Answer, TimeSpan Pause)> AskAsync(CallType type, DateTimeOffset deadline, CancellationToken stopping)
    {
        TimeSpan left = deadline - _time.GetUtcNow();
        if (left <= TimeSpan.Zero)
        {
            return (Unavailable, default);
        }

        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        limit.CancelAfter(left < Patience ? left : Patience);
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Post, new Uri("/integration/v1/meetings", UriKind.Relative))
            {
                Content = JsonContent.Create(new Opening(Camera: type is CallType.Video, Microphone: true, JoinDirectly: true)),
            };
            using HttpResponseMessage response = await _http.SendAsync(request, limit.Token).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Created)
            {
                string? link = Text(body, "url");
                if (MeetingLinks.LeadsTo(_meety, link, Text(body, "key")))
                {
                    return (new MeetingAnswer(link, null), default);
                }

                ForeignLink(_logger, $"{MeetyOptions.SectionName}:{nameof(MeetyOptions.PublicUrl)}");
                return (Unavailable, default);
            }

            string? problem = Text(body, "type");
            switch (response.StatusCode, problem)
            {
                case (HttpStatusCode.ServiceUnavailable, ServerBusy):
                    return (null, response.Headers.RetryAfter?.Delta ?? BusyPause);
                case (HttpStatusCode.ServiceUnavailable, CapacityReached):
                    NoFreeMeeting(_logger);
                    return (new MeetingAnswer(null, CallFailure.NoFreeMeeting), default);
                case ( >= HttpStatusCode.InternalServerError, _):
                    NotCreated(_logger, (int)response.StatusCode);
                    return (Unavailable, default);
                default:
                    Refused(_logger, (int)response.StatusCode, response.StatusCode switch
                    {
                        HttpStatusCode.Unauthorized => $"the key in {MeetyOptions.SectionName}:{nameof(MeetyOptions.ApiKey)} is wrong",
                        HttpStatusCode.NotFound => "its integration API is switched off, or the address is wrong",
                        HttpStatusCode.TooManyRequests => "there were too many requests with a wrong key",
                        _ => "its version does not fit this version of Nexus",
                    });
                    return (Unavailable, default);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException
            || (exception is OperationCanceledException && !stopping.IsCancellationRequested))
        {
            // A meeting may exist all the same. Nobody joins it, so it ends by itself.
            NotReachable(_logger, exception is OperationCanceledException ? "no answer in time" : exception.GetType().Name);
            return (Unavailable, default);
        }
    }

    /// <summary>One text from the answer. Everything else in it is ignored, as Meety asks.</summary>
    private static string? Text(string body, string name)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind is JsonValueKind.Object
                && document.RootElement.TryGetProperty(name, out JsonElement value) && value.ValueKind is JsonValueKind.String
                ? value.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>How the link opens: in the conversation, without Meety's page for choosing devices.</summary>
    private sealed record Opening(bool Camera, bool Microphone, bool JoinDirectly);

    [LoggerMessage(EventId = 4000, Level = LogLevel.Warning, Message = "Meety has no free meeting")]
    private static partial void NoFreeMeeting(ILogger logger);

    [LoggerMessage(EventId = 4001, Level = LogLevel.Warning, Message = "Meety was busy twice in a row or for too long")]
    private static partial void StillBusy(ILogger logger);

    [LoggerMessage(EventId = 4002, Level = LogLevel.Warning, Message = "Meety could not create a meeting (status {Status})")]
    private static partial void NotCreated(ILogger logger, int status);

    [LoggerMessage(EventId = 4003, Level = LogLevel.Warning, Message = "Meety cannot be reached: {Reason}")]
    private static partial void NotReachable(ILogger logger, string reason);

    [LoggerMessage(EventId = 4004, Level = LogLevel.Error, Message = "Meety refuses to create meetings (status {Status}): {Reason}")]
    private static partial void Refused(ILogger logger, int status, string reason);

    [LoggerMessage(EventId = 4005, Level = LogLevel.Error, Message = "Meety answered with a link that does not lead to a meeting at the address in {Setting}. It is not used")]
    private static partial void ForeignLink(ILogger logger, string setting);
}
