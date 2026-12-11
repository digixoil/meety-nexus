using System.Globalization;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Administration;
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
          user list [<part of a name>]
          user edit <login name> [--login <new login name>] [--name <new display name>]
          user disable <login name>
          user enable <login name>
          user delete <login name> --yes
          code create <login name>
          code withdraw <login name>
          device list <login name>
          device remove <login name> <device ID>
          device remove <login name> --all
        """;

    public static bool Knows(string? command) => command is "user" or "code" or "device";

    /// <returns>0, or 1 with a message on <paramref name="error"/>.</returns>
    public static async Task<int> RunAsync(string[] args, string socketPath, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        using HttpClient server = Connect(socketPath);
        try
        {
            await RunAsync(new Server(server), args, output).ConfigureAwait(false);
            return ExitCodes.Stopped;
        }
        catch (CommandException refused)
        {
            await error.WriteLineAsync(refused.Message).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            await error.WriteLineAsync($"No answer from a running server at {socketPath}.").ConfigureAwait(false);
        }

        return ExitCodes.Unexpected;
    }

    private static Task RunAsync(Server server, string[] args, TextWriter output) => args switch
    {
        ["user", "create", string login] => CreateUserAsync(server, login, null, output),
        ["user", "create", string login, "--name", string name] => CreateUserAsync(server, login, name, output),
        ["user", "list"] => ListUsersAsync(server, null, output),
        ["user", "list", string text] => ListUsersAsync(server, text, output),
        ["user", "edit", string login, "--login", string newLogin] => EditAsync(server, login, new(LoginName: newLogin), output),
        ["user", "edit", string login, "--name", string name] => EditAsync(server, login, new(DisplayName: name), output),
        ["user", "edit", string login, "--login", string newLogin, "--name", string name] => EditAsync(server, login, new(newLogin, name), output),
        ["user", "edit", string login, "--name", string name, "--login", string newLogin] => EditAsync(server, login, new(newLogin, name), output),
        ["user", "disable", string login] => DisableAsync(server, login, true, output),
        ["user", "enable", string login] => DisableAsync(server, login, false, output),
        ["user", "delete", string login] => ExplainDeletionAsync(server, login),
        ["user", "delete", string login, "--yes"] => DeleteUserAsync(server, login, output),
        ["code", "create", string login] => CreateCodeAsync(server, login, output),
        ["code", "withdraw", string login] => WithdrawCodeAsync(server, login, output),
        ["device", "list", string login] => ListDevicesAsync(server, login, output),
        ["device", "remove", string login, "--all"] => RemoveDevicesAsync(server, login, output),
        ["device", "remove", string login, string device] => RemoveDeviceAsync(server, login, device, output),
        _ => throw new CommandException(Usage),
    };

    private static async Task CreateUserAsync(Server server, string login, string? name, TextWriter output)
    {
        UserInfo user = await server.SendAsync<UserInfo>(HttpMethod.Post, "users", new UserEndpoints.CreateUserRequest(login, name)).ConfigureAwait(false);
        await output.WriteLineAsync($"Created {user.LoginName} ({user.DisplayName}).").ConfigureAwait(false);
    }

    private static async Task ListUsersAsync(Server server, string? text, TextWriter output)
    {
        string? after = null;
        do
        {
            UserEndpoints.UsersAnswer page = await server.SendAsync<UserEndpoints.UsersAnswer>(HttpMethod.Get, "users?"
                + (text is null ? null : $"search={Uri.EscapeDataString(text)}&") + (after is null ? null : $"after={Uri.EscapeDataString(after)}")).ConfigureAwait(false);
            foreach (UserInfo user in page.Users)
            {
                string state = user.Disabled ? "disabled" : $"{user.Devices} devices, {user.Connected} connected{(user.CodeExpiresAt is null ? null : ", unused code")}";
                await output.WriteLineAsync($"{user.LoginName,-32}  {user.DisplayName}  ({state})").ConfigureAwait(false);
            }

            after = page.More ? page.Users[^1].LoginName : null;
        }
        while (after is not null);
    }

    private static async Task EditAsync(Server server, string login, UserEndpoints.ChangeUserRequest change, TextWriter output)
    {
        UserInfo user = await server.FindAsync(login).ConfigureAwait(false);
        user = await server.SendAsync<UserInfo>(HttpMethod.Patch, $"users/{user.Id}", change).ConfigureAwait(false);
        await output.WriteLineAsync($"Now {user.LoginName} ({user.DisplayName}).").ConfigureAwait(false);
    }

    private static async Task DisableAsync(Server server, string login, bool disabled, TextWriter output)
    {
        UserInfo user = await server.FindAsync(login).ConfigureAwait(false);
        await server.SendAsync(HttpMethod.Patch, $"users/{user.Id}", new UserEndpoints.ChangeUserRequest(Disabled: disabled)).ConfigureAwait(false);
        await output.WriteLineAsync(disabled
            ? $"Disabled {user.LoginName}. All devices are signed out."
            : $"Enabled {user.LoginName}. To sign in again: code create {user.LoginName}").ConfigureAwait(false);
    }

    private static async Task ExplainDeletionAsync(Server server, string login)
    {
        UserInfo user = await server.FindAsync(login).ConfigureAwait(false);
        throw new CommandException(
            $"This deletes {user.LoginName} ({user.DisplayName}) with {user.Devices} devices, the personal directory and the settings. It cannot be undone. Repeat it with --yes.");
    }

    private static async Task DeleteUserAsync(Server server, string login, TextWriter output)
    {
        UserInfo user = await server.FindAsync(login).ConfigureAwait(false);
        await server.SendAsync(HttpMethod.Delete, $"users/{user.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"Deleted {user.LoginName}.").ConfigureAwait(false);
    }

    private static async Task CreateCodeAsync(Server server, string login, TextWriter output)
    {
        UserInfo user = await server.FindAsync(login).ConfigureAwait(false);
        UserEndpoints.CodeAnswer code = await server.SendAsync<UserEndpoints.CodeAnswer>(HttpMethod.Post, $"users/{user.Id}/code").ConfigureAwait(false);
        await output.WriteLineAsync($"""
            Code for {user.LoginName}: {code.Code}
            Or open:  {code.Url}
            Works once, until {Text(code.ExpiresAt)}. Earlier codes no longer work.
            """).ConfigureAwait(false);
    }

    private static async Task WithdrawCodeAsync(Server server, string login, TextWriter output)
    {
        UserInfo user = await server.FindAsync(login).ConfigureAwait(false);
        await server.SendAsync(HttpMethod.Delete, $"users/{user.Id}/code").ConfigureAwait(false);
        await output.WriteLineAsync($"{user.LoginName} has no unused code any more.").ConfigureAwait(false);
    }

    private static async Task ListDevicesAsync(Server server, string login, TextWriter output)
    {
        UserInfo user = await server.FindAsync(login).ConfigureAwait(false);
        foreach (DeviceInfo device in (await server.SendAsync<UserEndpoints.UserDevicesAnswer>(HttpMethod.Get, $"users/{user.Id}/devices").ConfigureAwait(false)).Devices)
        {
            string contact = device.Connected ? "connected" : $"last contact {Text(device.LastContactAt)}";
            await output.WriteLineAsync($"{device.Id}  {device.Name}  (signed in {Text(device.EnrolledAt)}, {contact})").ConfigureAwait(false);
        }
    }

    private static async Task RemoveDevicesAsync(Server server, string login, TextWriter output)
    {
        UserInfo user = await server.FindAsync(login).ConfigureAwait(false);
        int removed = (await server.SendAsync<UserEndpoints.RemovedAnswer>(HttpMethod.Delete, $"users/{user.Id}/devices").ConfigureAwait(false)).Removed;
        await output.WriteLineAsync($"Signed out {removed} devices of {user.LoginName}.").ConfigureAwait(false);
    }

    private static async Task RemoveDeviceAsync(Server server, string login, string device, TextWriter output)
    {
        if (!Guid.TryParse(device, out Guid id))
        {
            throw new CommandException($"Name the device by its ID, see: device list {login}");
        }

        UserInfo user = await server.FindAsync(login).ConfigureAwait(false);
        await server.SendAsync(HttpMethod.Delete, $"users/{user.Id}/devices/{id}").ConfigureAwait(false);
        await output.WriteLineAsync($"Signed out the device of {user.LoginName}.").ConfigureAwait(false);
    }

    private static string Text(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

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

    /// <summary>The message is for the operator.</summary>
    private sealed class CommandException(string message) : Exception(message);

    /// <summary>Requests to the Admin API. A refusal becomes a <see cref="CommandException"/>.</summary>
    private sealed class Server(HttpClient client)
    {
        public async Task<UserInfo> FindAsync(string login) =>
            (await SendAsync<UserEndpoints.UsersAnswer>(HttpMethod.Get, $"users?loginName={Uri.EscapeDataString(login)}").ConfigureAwait(false)).Users is [UserInfo user]
                ? user
                : throw new CommandException("There is no such user.");

        public async Task<T> SendAsync<T>(HttpMethod method, string path, object? content = null)
        {
            using HttpResponseMessage response = await GetResponseAsync(method, path, content).ConfigureAwait(false);
            return (await response.Content.ReadFromJsonAsync<T>().ConfigureAwait(false))!;
        }

        public async Task SendAsync(HttpMethod method, string path, object? content = null) =>
            (await GetResponseAsync(method, path, content).ConfigureAwait(false)).Dispose();

        private async Task<HttpResponseMessage> GetResponseAsync(HttpMethod method, string path, object? content)
        {
            using HttpRequestMessage request = new(method, new Uri(path, UriKind.Relative));
            request.Content = content is null ? null : JsonContent.Create(content);
            HttpResponseMessage response = await client.SendAsync(request).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return response;
            }

            using (response)
            {
                throw new CommandException(await ReasonAsync(response).ConfigureAwait(false));
            }
        }

        private static async Task<string> ReasonAsync(HttpResponseMessage response)
        {
            try
            {
                if (await response.Content.ReadFromJsonAsync<ProblemDetails>().ConfigureAwait(false) is { Title: { } title })
                {
                    return title;
                }
            }
            catch (JsonException)
            {
                // Not from this API.
            }

            return $"The server answered {(int)response.StatusCode}.";
        }
    }
}
