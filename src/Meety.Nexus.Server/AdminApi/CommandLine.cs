using System.Net.Http.Json;
using System.Net.Sockets;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.Mvc;

namespace Meety.Nexus.Server.AdminApi;

/// <summary>Commands for the operator. They ask the running server through the local socket, so every
/// rule and lock applies to them as well.</summary>
public static class CommandLine
{
    private const string Usage = """
        Usage:
          user create <login name> [--name <display name>]
          code create <login name>
        """;

    public static bool Knows(string? command) => command is "user" or "code";

    /// <returns>0, or 1 with a message on <paramref name="error"/>.</returns>
    public static async Task<int> RunAsync(string[] args, string socketPath, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        using HttpClient server = Connect(socketPath);
        try
        {
            string? problem = args switch
            {
                ["user", "create", string login] => await CreateUserAsync(server, login, null, output).ConfigureAwait(false),
                ["user", "create", string login, "--name", string name] => await CreateUserAsync(server, login, name, output).ConfigureAwait(false),
                ["code", "create", string login] => await CreateCodeAsync(server, login, output).ConfigureAwait(false),
                _ => Usage,
            };
            if (problem is null)
            {
                return ExitCodes.Stopped;
            }

            await error.WriteLineAsync(problem).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            await error.WriteLineAsync($"No answer from a running server at {socketPath}.").ConfigureAwait(false);
        }

        return ExitCodes.Unexpected;
    }

    private static HttpClient Connect(string socketPath)
    {
        SocketsHttpHandler handler = new()
        {
            UseProxy = false,
            ConnectCallback = async (_, cancellationToken) =>
            {
                Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        return new HttpClient(handler) { BaseAddress = new Uri("http://localhost/admin/v1/"), Timeout = TimeSpan.FromSeconds(30) };
    }

    private static async Task<string?> CreateUserAsync(HttpClient server, string login, string? name, TextWriter output)
    {
        (Person? user, string? problem) = await SendAsync<Person>(
            server, HttpMethod.Post, "users", new AdminEndpoints.CreateUserRequest(login, name)).ConfigureAwait(false);
        if (user is not null)
        {
            await output.WriteLineAsync($"Created {user.LoginName} ({user.DisplayName}).").ConfigureAwait(false);
        }

        return problem;
    }

    private static async Task<string?> CreateCodeAsync(HttpClient server, string login, TextWriter output)
    {
        (AdminEndpoints.UsersAnswer? found, string? problem) = await SendAsync<AdminEndpoints.UsersAnswer>(
            server, HttpMethod.Get, $"users?loginName={Uri.EscapeDataString(login)}", null).ConfigureAwait(false);
        if (found is null)
        {
            return problem;
        }

        if (found.Users.Count == 0)
        {
            return "There is no such user.";
        }

        (AdminEndpoints.CodeAnswer? code, problem) = await SendAsync<AdminEndpoints.CodeAnswer>(
            server, HttpMethod.Post, $"users/{found.Users[0].Id}/code", null).ConfigureAwait(false);
        if (code is not null)
        {
            await output.WriteLineAsync($"""
                Code for {found.Users[0].LoginName}: {code.Code}
                Or open:  {code.Url}
                Works once, until {code.ExpiresAt.UtcDateTime:yyyy-MM-dd HH:mm} UTC. Earlier codes no longer work.
                """).ConfigureAwait(false);
        }

        return problem;
    }

    private static async Task<(T? Result, string? Problem)> SendAsync<T>(HttpClient server, HttpMethod method, string path, object? content)
        where T : class
    {
        using HttpRequestMessage request = new(method, new Uri(path, UriKind.Relative));
        request.Content = content is null ? null : JsonContent.Create(content);
        using HttpResponseMessage response = await server.SendAsync(request).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return (await response.Content.ReadFromJsonAsync<T>().ConfigureAwait(false), null);
        }

        ProblemDetails? problem = await response.Content.ReadFromJsonAsync<ProblemDetails>().ConfigureAwait(false);
        return (null, problem?.Title ?? $"The server answered {(int)response.StatusCode}.");
    }
}
