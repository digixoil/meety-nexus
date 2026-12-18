using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Storage;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.Meetings;

/// <summary>What became of the request for a meeting: a link, or the reason why there is none.</summary>
public sealed record MeetingAnswer(string? Link, CallFailure? Failure);

public enum PlanningFailure
{
    /// <summary>Meety plans no meetings: it has no signing secret.</summary>
    Off,

    /// <summary>Meety does not take these times; <see cref="PlanningAnswer.Field"/> says which one.</summary>
    InvalidTimes,

    /// <summary>Meety was not reachable, or refused for another reason.</summary>
    Unavailable,
}

/// <summary>The link of a planned meeting, or why there is none.</summary>
public sealed record PlanningAnswer(string? Link, PlanningFailure? Failure, string? Field = null);

/// <summary>What Nexus knows about Meety, and since when.</summary>
/// <param name="Reachable">It answered.</param>
/// <param name="IntegrationApi">Whether it accepts requests for meetings from other programs; <c>null</c> if unknown.</param>
/// <param name="Version">Its version; <c>null</c> if unknown.</param>
/// <param name="CheckedAt">When Nexus asked.</param>
public sealed record MeetyState(bool Reachable, bool? IntegrationApi, string? Version, DateTimeOffset CheckedAt);

/// <summary>What Meety says about a meeting that it has created.</summary>
public enum MeetingPresence
{
    /// <summary>Meety says nothing at all at the moment.</summary>
    NoAnswer,

    /// <summary>Meety does not know this meeting, or cannot tell. That is no sign that it is over.</summary>
    Unknown,

    /// <summary>It exists. Perhaps nobody is in it.</summary>
    Running,

    /// <summary>It has ended and does not come back.</summary>
    Over,
}

/// <summary>What one participant needs to enter a meeting without Meety's page.</summary>
/// <param name="ServerUrl">Of the media server.</param>
/// <param name="AccessToken">Whoever has it can enter the meeting under this name.</param>
/// <param name="ExpiresInSeconds">The time to enter.</param>
public sealed record MediaCredentials(string ServerUrl, string AccessToken, int ExpiresInSeconds);

/// <param name="Credentials"><c>null</c> if there are none now.</param>
/// <param name="Busy">Meety has asked to come back a little later.</param>
public sealed record MediaCredentialsAnswer(MediaCredentials? Credentials, bool Busy = false);

public enum MeetingRequestResult
{
    Created,
    NoFreeMeeting,

    /// <summary>Meety was not reachable, busy for too long, or could not create it.</summary>
    Unavailable,
}

/// <param name="At">When the answer came.</param>
/// <param name="Result">What became of it.</param>
public sealed record LastMeetingRequest(DateTimeOffset At, MeetingRequestResult Result);

/// <summary>Asks Meety for meetings, with nothing but its published integration API.</summary>
public sealed partial class MeetyClient : IDisposable
{
    private const string ServerBusy = "urn:meety:server-busy";
    private const string CapacityReached = "urn:meety:capacity-reached";
    private const string InvalidSchedule = "urn:meety:invalid-schedule";
    private const string ConferenceNotFound = "urn:meety:conference-not-found";
    private const string ConferenceFull = "urn:meety:conference-full";

    /// <summary>Slightly longer than Meety itself waits for LiveKit.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan CheckPatience = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan PresencePatience = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CredentialsPatience = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan BusyPause = TimeSpan.FromSeconds(2);
    private static readonly MeetingAnswer Unavailable = new(null, CallFailure.Unavailable);

    private readonly HttpClient _http;
    private readonly Uri _meety;
    private readonly AuthenticationHeaderValue _key;
    private readonly TimeProvider _time;
    private readonly ILogger<MeetyClient> _logger;
    private int _reportedOld;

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
        _key = new AuthenticationHeaderValue("Bearer", options.Value.ApiKey);
    }

    /// <summary>Since the start of this server; <c>null</c> if there was none.</summary>
    public LastMeetingRequest? LastRequest { get; private set; }

    /// <summary>Creates one meeting. Only an answer that says "not started" is repeated, once:
    /// otherwise a second meeting could stay behind.</summary>
    /// <param name="type">Both people have agreed to it: one by calling, the other by accepting. <c>null</c> for a meeting
    /// without a call: its link is passed on, so everybody decides about the own devices on Meety's page.</param>
    /// <param name="deadline">There is no waiting beyond it.</param>
    /// <param name="stopping">Ends the request and the waiting.</param>
    public async Task<MeetingAnswer> CreateAsync(CallType? type, DateTimeOffset deadline, CancellationToken stopping)
    {
        long began = Stopwatch.GetTimestamp();
        MeetingAnswer answer = await AskPatientlyAsync(type, deadline, stopping).ConfigureAwait(false);
        MeetingRequestResult result = answer.Failure switch
        {
            null => MeetingRequestResult.Created,
            CallFailure.NoFreeMeeting => MeetingRequestResult.NoFreeMeeting,
            _ => MeetingRequestResult.Unavailable,
        };
        LastRequest = new LastMeetingRequest(_time.GetUtcNow(), result);
        Metrics.MeetingRequests.Record(Stopwatch.GetElapsedTime(began).TotalSeconds, new KeyValuePair<string, object?>("outcome", result.ToString()));
        return answer;
    }

    /// <summary>A link for a meeting at a planned time. Meety creates nothing now and keeps nothing; the link starts
    /// the meeting when somebody joins from shortly before the start until the end. It cannot be withdrawn.</summary>
    public async Task<PlanningAnswer> ScheduleAsync(DateTimeOffset startsAt, DateTimeOffset endsAt, CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Patience);
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Post, new Uri("/integration/v1/scheduled-meetings", UriKind.Relative))
            {
                Content = JsonContent.Create(new Schedule(startsAt, endsAt)),
            };
            request.Headers.Authorization = _key;
            using HttpResponseMessage response = await _http.SendAsync(request, limit.Token).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
            switch (response.StatusCode, Text(body, "type"))
            {
                case (HttpStatusCode.Created, _):
                    string? link = Text(body, "url");
                    if (MeetingLinks.LeadsTo(_meety, link, Text(body, "key")))
                    {
                        return new PlanningAnswer(link, null);
                    }

                    ForeignLink(_logger, $"{MeetyOptions.SectionName}:{nameof(MeetyOptions.PublicUrl)}");
                    return new PlanningAnswer(null, PlanningFailure.Unavailable);
                case (HttpStatusCode.BadRequest, InvalidSchedule):
                    return new PlanningAnswer(null, PlanningFailure.InvalidTimes, Text(body, "field"));
                case (HttpStatusCode.NotFound, _):
                    PlansNothing(_logger);
                    return new PlanningAnswer(null, PlanningFailure.Off);
                case ( >= HttpStatusCode.InternalServerError, _):
                    NotCreated(_logger, (int)response.StatusCode);
                    return new PlanningAnswer(null, PlanningFailure.Unavailable);
                default:
                    Refused(_logger, (int)response.StatusCode, WhyRefused(response.StatusCode));
                    return new PlanningAnswer(null, PlanningFailure.Unavailable);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            NotReachable(_logger, exception is OperationCanceledException ? "no answer in time" : exception.GetType().Name);
            return new PlanningAnswer(null, PlanningFailure.Unavailable);
        }
    }

    /// <summary>Asks for nothing that Meety would have to create, and without using the key for it.</summary>
    public async Task<MeetyState> CheckAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(CheckPatience);
        (HttpStatusCode? status, string body) = await LookAsync("/system/component-identity", limit.Token).ConfigureAwait(false);
        if (status is null)
        {
            return new MeetyState(false, null, null, _time.GetUtcNow());
        }

        // Meety describes the API exactly while it is switched on, also to somebody without a key.
        (HttpStatusCode? integration, _) = await LookAsync("/integration/openapi/v1.json", limit.Token).ConfigureAwait(false);
        bool? on = integration switch
        {
            HttpStatusCode.NotFound => false,
            HttpStatusCode.OK => true,
            _ => null,
        };
        string? version = status is HttpStatusCode.OK ? Text(body, "version") : null;
        if (MeetyVersion.IsTooOld(version) && Interlocked.Exchange(ref _reportedOld, 1) == 0)
        {
            TooOld(_logger, version!, MeetyVersion.Oldest);
        }

        return new MeetyState(true, on, version, _time.GetUtcNow());
    }

    /// <summary>Asks whether a meeting is still running. This does not keep it alive.</summary>
    /// <param name="link">What Meety called the link to the meeting.</param>
    /// <param name="cancellationToken">Ends the request.</param>
    /// <returns>With the reason for the log, which names neither the link nor the key.</returns>
    public async Task<(MeetingPresence Presence, string Reason)> LookForAsync(string link, CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(PresencePatience);
        (HttpStatusCode? status, string body) = await LookAsync($"/integration/v1/meetings/{MeetingLinks.KeyOf(link)}", limit.Token, _key).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        MeetingPresence presence = (status, status is HttpStatusCode.OK ? Running(body) : null) switch
        {
            (_, true) => MeetingPresence.Running,
            (_, false) => MeetingPresence.Over,
            (HttpStatusCode.OK or HttpStatusCode.NotFound, _) => MeetingPresence.Unknown,
            _ => MeetingPresence.NoAnswer,
        };
        return (presence, status is { } answered ? $"status {(int)answered}" : "no answer");
    }

    /// <summary>Asks once for what a participant needs to enter a meeting. The meeting does not notice it.</summary>
    /// <param name="link">What Meety called the link to the meeting.</param>
    /// <param name="displayName">The name that the other one sees.</param>
    /// <param name="role">Meety gives each of the two one place, however often they ask.</param>
    /// <param name="cancellationToken">Ends the request.</param>
    public async Task<MediaCredentialsAnswer> CredentialsAsync(string link, string displayName, CallRole role, CancellationToken cancellationToken)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(CredentialsPatience);
        MediaCredentialsAnswer answer;
        string outcome;
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Post, new Uri($"/integration/v1/meetings/{MeetingLinks.KeyOf(link)}/media-credentials", UriKind.Relative))
            {
                Content = JsonContent.Create(new Entrant(displayName, role is CallRole.Caller ? "caller" : "recipient")),
            };
            request.Headers.Authorization = _key;
            using HttpResponseMessage response = await _http.SendAsync(request, limit.Token).ConfigureAwait(false);
            (answer, outcome) = Credentials(response.StatusCode, await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            NotReachable(_logger, exception is OperationCanceledException ? "no answer in time" : exception.GetType().Name);
            (answer, outcome) = (new MediaCredentialsAnswer(null), "Unavailable");
        }

        Metrics.MediaCredentials.Add(1, new KeyValuePair<string, object?>("outcome", outcome));
        return answer;
    }

    public void Dispose() => _http.Dispose();

    private (MediaCredentialsAnswer Answer, string Outcome) Credentials(HttpStatusCode status, string body)
    {
        if (status is HttpStatusCode.OK)
        {
            if (Text(body, "serverUrl") is { } server && IsMediaServer(server) && Text(body, "accessToken") is { Length: > 0 } token
                && Read<int?>(body, "expiresInSeconds", value => value.ValueKind is JsonValueKind.Number && value.TryGetInt32(out int seconds) ? seconds : null) is { } left and > 0)
            {
                return (new MediaCredentialsAnswer(new MediaCredentials(server, token, left)), "Given");
            }

            UnusableCredentials(_logger);
            return (new MediaCredentialsAnswer(null), "Refused");
        }

        switch (status, Text(body, "type"))
        {
            case (HttpStatusCode.ServiceUnavailable, ServerBusy):
                return (new MediaCredentialsAnswer(null, Busy: true), "Busy");
            case ( >= HttpStatusCode.InternalServerError, _):
                NoCredentials(_logger, (int)status, "it cannot at the moment");
                return (new MediaCredentialsAnswer(null), "Unavailable");
            case (HttpStatusCode.NotFound, ConferenceNotFound): // Perhaps the call ends in a moment. The watcher finds out.
                NoCredentials(_logger, (int)status, "the meeting is not running");
                return (new MediaCredentialsAnswer(null), "Unavailable");
            case (HttpStatusCode.Conflict, ConferenceFull):
                NoCredentials(_logger, (int)status, "the meeting is full");
                return (new MediaCredentialsAnswer(null), "Unavailable");
            default:
                CredentialsRefused(_logger, (int)status, status switch
                {
                    HttpStatusCode.NotFound => $"it is older than {MeetyVersion.Oldest}, or its integration API is switched off",
                    _ => WhyRefused(status),
                });
                return (new MediaCredentialsAnswer(null), "Refused");
        }
    }

    /// <summary>The media server can have any host. It is encrypted wherever Meety itself is.</summary>
    private bool IsMediaServer(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out Uri? server) && server.UserInfo.Length == 0
        && (server.Scheme == Uri.UriSchemeWss || (server.Scheme == Uri.UriSchemeWs && _meety.Scheme == Uri.UriSchemeHttp));

    private static string WhyRefused(HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized => $"the key in {MeetyOptions.SectionName}:{nameof(MeetyOptions.ApiKey)} is wrong",
        HttpStatusCode.NotFound => "its integration API is switched off, or the address is wrong",
        HttpStatusCode.TooManyRequests => "there were too many requests with a wrong key",
        _ => "its version does not fit this version of Nexus",
    };

    private async Task<(HttpStatusCode? Status, string Body)> LookAsync(string path, CancellationToken cancellationToken, AuthenticationHeaderValue? key = null)
    {
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, new Uri(path, UriKind.Relative));
            request.Headers.Authorization = key;
            using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or OperationCanceledException)
        {
            return (null, string.Empty);
        }
    }

    private async Task<MeetingAnswer> AskPatientlyAsync(CallType? type, DateTimeOffset deadline, CancellationToken stopping)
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

    /// <returns>No answer if Meety asks to come back after the pause.</returns>
    private async Task<(MeetingAnswer? Answer, TimeSpan Pause)> AskAsync(CallType? type, DateTimeOffset deadline, CancellationToken stopping)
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
                Content = JsonContent.Create(type is null
                    ? new Opening(false, false, false, false)
                    : new Opening(Camera: type is CallType.Video, Microphone: true, JoinDirectly: true, CloseOnLeave: true)),
            };
            request.Headers.Authorization = _key;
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
                    Refused(_logger, (int)response.StatusCode, WhyRefused(response.StatusCode));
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
    private static string? Text(string body, string name) =>
        Read(body, name, value => value.ValueKind is JsonValueKind.String ? value.GetString() : null);

    private static bool? Running(string body) =>
        Read<bool?>(body, "running", value => value.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null });

    private static T? Read<T>(string body, string name, Func<JsonElement, T?> read)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind is JsonValueKind.Object && document.RootElement.TryGetProperty(name, out JsonElement value) ? read(value) : default;
        }
        catch (JsonException)
        {
            return default;
        }
    }

    /// <summary>How the link opens: in the conversation, without Meety's page for choosing devices; leaving
    /// closes the meeting's tab (Meety before 0.4.2 ignores that and shows its own page).</summary>
    private sealed record Opening(bool Camera, bool Microphone, bool JoinDirectly, bool CloseOnLeave);

    private sealed record Entrant(string DisplayName, string Participant);

    private sealed record Schedule(DateTimeOffset StartsAt, DateTimeOffset EndsAt);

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

    [LoggerMessage(EventId = 4006, Level = LogLevel.Warning, Message = "Meety gives no media credentials (status {Status}): {Reason}")]
    private static partial void NoCredentials(ILogger logger, int status, string reason);

    [LoggerMessage(EventId = 4007, Level = LogLevel.Error, Message = "Meety refuses media credentials (status {Status}): {Reason}")]
    private static partial void CredentialsRefused(ILogger logger, int status, string reason);

    [LoggerMessage(EventId = 4008, Level = LogLevel.Error, Message = "Meety answered with media credentials that are incomplete, or with an address of the media server that is not encrypted. They are not used")]
    private static partial void UnusableCredentials(ILogger logger);

    [LoggerMessage(EventId = 4010, Level = LogLevel.Warning, Message = "Meety plans no meetings: it has no signing secret, or its integration API is off")]
    private static partial void PlansNothing(ILogger logger);

    [LoggerMessage(EventId = 4009, Level = LogLevel.Warning, Message = "Meety {Version} is older than this Nexus needs. Update it to {Needed} or later")]
    private static partial void TooOld(ILogger logger, string version, string needed);
}
