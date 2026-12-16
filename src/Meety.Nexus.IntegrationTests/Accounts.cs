using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Meety.Nexus.Server.AdminApi;

namespace Meety.Nexus.IntegrationTests;

/// <summary>What an operator, a program and a browser do, as short calls.</summary>
internal static class Accounts
{
    public sealed record Answer(HttpStatusCode Status, JsonElement Body, HttpResponseHeaders Headers)
    {
        public string? Type => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty("type", out JsonElement type) ? type.GetString() : null;
    }

    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    /// <summary>Runs a command like the operator and returns what it prints.</summary>
    public static async Task<(int ExitCode, string Output, string Error)> CommandAsync(this ITestServer server, params string[] args)
    {
        await using StringWriter output = new();
        await using StringWriter error = new();
        int exitCode = await CommandLine.RunAsync(args, server.SocketPath, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    public static async Task CreateUserAsync(this ITestServer server, string login, string? name = null)
    {
        (int exitCode, _, string error) = await server.CommandAsync(["user", "create", login, .. name is null ? Array.Empty<string>() : ["--name", name]]);
        Assert.Equal((0, string.Empty), (exitCode, error));
    }

    public static async Task<string> CreateCodeAsync(this ITestServer server, string login)
    {
        (int exitCode, string output, string error) = await server.CommandAsync("code", "create", login);
        Assert.Equal((0, string.Empty), (exitCode, error));
        return output.Split('\n')[0].Split(": ")[1].Trim();
    }

    public static Task<Answer> EnrolAsync(this ITestServer server, string code, string device = "Test device", string? origin = null, string? cookie = null, string? chosen = null) =>
        server.SendAsync(HttpMethod.Post, "/api/v1/devices", new { code, deviceName = device, token = chosen }, origin: origin, cookie: cookie);

    /// <summary>A new user with a signed-in program.</summary>
    /// <returns>The token.</returns>
    public static async Task<string> SignInAsync(this ITestServer server, string login, string? name = null)
    {
        await server.CreateUserAsync(login, name);
        Answer enrolled = await server.EnrolAsync(await server.CreateCodeAsync(login));
        Assert.Equal(HttpStatusCode.Created, enrolled.Status);
        return enrolled.Body.GetProperty("token").GetString()!;
    }

    public static async Task<Answer> SendAsync(
        this ITestServer server, HttpMethod method, string path, object? content = null,
        string? token = null, string? origin = null, string? cookie = null, HttpClient? through = null)
    {
        using HttpRequestMessage request = new(method, new Uri(path, UriKind.Relative));
        request.Content = content as HttpContent ?? (content is null ? null : JsonContent.Create(content));
        request.Headers.Authorization = token is null ? null : new AuthenticationHeaderValue("Bearer", token);
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        if (cookie is not null)
        {
            request.Headers.Add("Cookie", cookie);
        }

        using HttpResponseMessage response = await (through ?? server.Client).SendAsync(request, Cancelled);
        string text = await response.Content.ReadAsStringAsync(Cancelled);
        JsonElement body = text.StartsWith('{') ? JsonSerializer.Deserialize<JsonElement>(text) : default;
        return new Answer(response.StatusCode, body, response.Headers);
    }

    /// <summary>A client that uses the local socket.</summary>
    public static HttpClient LocalClient(this ITestServer server) => new(new SocketsHttpHandler
    {
        ConnectCallback = async (_, cancellationToken) =>
        {
            Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(server.SocketPath), cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        },
    })
    { BaseAddress = new Uri("http://localhost") };
}

/// <summary>A clock that a test sets forward. It reads the system time only once, because that can
/// jump back during a test, for example on a virtual machine.</summary>
internal sealed class AdjustableClock : TimeProvider
{
    private readonly DateTimeOffset _start = System.GetUtcNow();
    private readonly long _started = Stopwatch.GetTimestamp();
    private long _ahead;

    public override DateTimeOffset GetUtcNow() => _start + Stopwatch.GetElapsedTime(_started) + TimeSpan.FromTicks(Interlocked.Read(ref _ahead));

    public void Forward(TimeSpan time) => Interlocked.Add(ref _ahead, time.Ticks);
}
