using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Meety.Nexus.Server.AdminApi;

namespace Meety.Nexus.IntegrationTests;

/// <summary>What Nexus Admin does in a browser.</summary>
public sealed class AdminPage(RunningServer server)
{
    public const string Password = "correct horse battery";

    public sealed record Answer(HttpStatusCode Status, JsonElement Body, DateTimeOffset? SessionEnds, string? SetCookie)
    {
        public string? Type => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty("type", out JsonElement type) ? type.GetString() : null;
    }

    /// <summary>Name and value.</summary>
    public string? Cookie { get; set; }

    /// <summary>A new administrator who has set a password.</summary>
    public static async Task<AdminPage> SignInAsync(RunningServer server, string name = "root")
    {
        AdminPage page = new(server);
        Assert.Equal(HttpStatusCode.Created, (await page.SetupAsync(await NewLinkAsync(server, "create", name))).Status);
        return page;
    }

    /// <returns>The code in the link that the command prints.</returns>
    public static async Task<string> NewLinkAsync(RunningServer server, string command, string name = "root")
    {
        (int exitCode, string output, string error) = await server.CommandAsync("admin", command, name);
        Assert.Equal((0, string.Empty), (exitCode, error));
        string link = output.Split('\n')[0].Split("open:")[1].Trim();
        Assert.StartsWith($"{RunningServer.AdminOrigin}/#setup=", link, StringComparison.Ordinal);
        return link.Split("#setup=")[1];
    }

    public Task<Answer> SetupAsync(string code, string password = Password) => SendAsync(HttpMethod.Post, "setup", new { code, password });

    public Task<Answer> SignInAsync(string name, string password) => SendAsync(HttpMethod.Post, "session", new { name, password });

    public Task<Answer> GetAsync(string path, bool byPerson = false) => SendAsync(HttpMethod.Get, path, byPerson: byPerson);

    public async Task<Answer> SendAsync(
        HttpMethod method, string path, object? content = null, bool byPerson = true, string? origin = RunningServer.AdminOrigin, HttpClient? through = null)
    {
        using HttpRequestMessage request = new(method, new Uri($"/admin/v1/{path}", UriKind.Relative));
        request.Content = content is null ? null : JsonContent.Create(content);
        if (Cookie is not null)
        {
            request.Headers.Add("Cookie", Cookie);
        }

        if (origin is not null && method != HttpMethod.Get)
        {
            request.Headers.Add("Origin", origin);
        }

        if (byPerson)
        {
            request.Headers.Add(AdministratorSignIn.ByPersonHeader, "1");
        }

        using HttpResponseMessage response = await (through ?? server.Admin).SendAsync(request, TestContext.Current.CancellationToken);
        Assert.True(response.Headers.CacheControl?.NoStore);
        string text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        string? cookie = response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies) ? cookies.Single() : null;
        if (cookie is not null)
        {
            Cookie = cookie.Split(';')[0];
        }

        DateTimeOffset? ends = response.Headers.TryGetValues(AdministratorSignIn.SessionEndsHeader, out IEnumerable<string>? end)
            ? DateTimeOffset.Parse(end.Single(), System.Globalization.CultureInfo.InvariantCulture)
            : null;
        return new Answer(response.StatusCode, text.StartsWith('{') ? JsonSerializer.Deserialize<JsonElement>(text) : default, ends, cookie);
    }
}
