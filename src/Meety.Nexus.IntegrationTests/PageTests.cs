using System.Net;
using Meety.Nexus.Server.Hosting;
using Microsoft.Extensions.Configuration;

namespace Meety.Nexus.IntegrationTests;

/// <summary>The two web applications, and the reverse proxy in front of them.</summary>
public sealed class PageTests(PostgresServer postgres) : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("nexus-pages-").FullName;

    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task EachApplication_IsHandedOutOnlyAtItsOwnEntrance()
    {
        await using RunningServer server = await StartWithPagesAsync();

        (string? page, HttpResponseMessage client) = await GetAsync(server.Client, "/");
        Assert.Equal("the client", page);
        Assert.Equal("text/html", client.Content.Headers.ContentType?.MediaType);
        Assert.True(client.Headers.CacheControl?.NoCache);
        (page, _) = await GetAsync(server.Admin, "/");
        Assert.Equal("the administration", page);

        (string? script, HttpResponseMessage asset) = await GetAsync(server.Client, "/assets/client-1.js");
        Assert.Equal("client()", script);
        Assert.Equal(TimeSpan.FromDays(365), asset.Headers.CacheControl?.MaxAge);

        using HttpClient local = server.LocalClient();
        foreach ((HttpClient where, string path) in ((HttpClient, string)[])
            [(server.Client, "/assets/admin-1.js"), (server.Admin, "/assets/client-1.js"), (server.Client, "/admin/index.html"), (server.Client, "/client/index.html"),
             (server.Client, "/..%2fadmin/index.html"), (server.Client, "/secret.txt"), (server.Client, "/..%2fsecret.txt"), (server.Client, "/assets/"), (local, "/")])
        {
            (string? text, HttpResponseMessage nothing) = await GetAsync(where, path);
            Assert.True(nothing.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest, $"{path}: {nothing.StatusCode}");
            Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
            Assert.True(nothing.StatusCode is HttpStatusCode.BadRequest || nothing.Headers.CacheControl?.NoStore == true, path);
        }
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/assets/client-1.js")]
    [InlineData("/version")]
    [InlineData("/nothing")]
    [InlineData("/api/v1/me")]
    public async Task EveryAnswer_KeepsForeignContentAway_AndGivesUpTheCamera(string path)
    {
        await using RunningServer server = await StartWithPagesAsync();

        (_, HttpResponseMessage answer) = await GetAsync(server.Client, path);

        string Header(string name) => Assert.Single(answer.Headers.GetValues(name));
        Assert.StartsWith("default-src 'none'; script-src 'self'; style-src 'self';", Header("Content-Security-Policy"), StringComparison.Ordinal);
        Assert.Contains("font-src 'self';", Header("Content-Security-Policy"), StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", Header("Content-Security-Policy"), StringComparison.Ordinal);
        Assert.Contains("camera=(), microphone=()", Header("Permissions-Policy"), StringComparison.Ordinal);
        Assert.Equal("no-referrer", Header("Referrer-Policy"));
        Assert.Equal("nosniff", Header("X-Content-Type-Options"));
        Assert.Equal("max-age=31536000", Header("Strict-Transport-Security"));
    }

    [Fact]
    public async Task HttpOnThisMachine_AsksNobodyForHttps()
    {
        await using RunningServer server = await StartWithPagesAsync(("Nexus:PublicBaseUrl", "http://127.0.0.1:8090"));

        Assert.False((await GetAsync(server.Client, "/")).Answer.Headers.Contains("Strict-Transport-Security"));
        Assert.True((await GetAsync(server.Admin, "/")).Answer.Headers.Contains("Strict-Transport-Security"));
    }

    [Fact]
    public async Task WithoutATrustedProxy_NobodyCanClaimAnAddress()
    {
        await using RunningServer server = await StartWithPagesAsync(("Nexus:Accounts:EnrolmentsPerMinute", "2"));

        Assert.Equal(HttpStatusCode.BadRequest, await SignInFromAsync(server, "203.0.113.1"));
        Assert.Equal(HttpStatusCode.BadRequest, await SignInFromAsync(server, "203.0.113.2"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await SignInFromAsync(server, "203.0.113.3"));
    }

    [Fact]
    public async Task BehindATrustedProxy_EveryCallerHasALimitOfTheirOwn_AndCannotChooseIt()
    {
        await using RunningServer server = await StartWithPagesAsync(
            ("Nexus:Accounts:EnrolmentsPerMinute", "2"), ("Nexus:Proxy:TrustedNetworks:0", "127.0.0.0/8"), ("Nexus:Proxy:TrustedNetworks:1", ""), ("Nexus:Proxy:TrustedNetworks:2", "10.1.0.0/16"));

        // What a caller writes into the header itself stands before the address that the proxy has seen.
        Assert.Equal(HttpStatusCode.BadRequest, await SignInFromAsync(server, "203.0.113.1"));
        Assert.Equal(HttpStatusCode.BadRequest, await SignInFromAsync(server, "198.51.100.7, 203.0.113.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await SignInFromAsync(server, "198.51.100.8, 203.0.113.1, 10.1.2.3"));
        Assert.Equal(HttpStatusCode.BadRequest, await SignInFromAsync(server, "203.0.113.2"));
    }

    [Theory]
    [InlineData("nonsense")]
    [InlineData("0.0.0.0/0")]
    [InlineData("::/0")]
    public async Task NetworksThatCannotBeMeant_StopTheStart(string network) => Assert.Equal(ExitCodes.SettingsRefused, await NexusServer.RunAsync(
        ["--Nexus:Database:ConnectionString=Host=db;Database=nexus", "--Nexus:PublicBaseUrl=https://nexus.test", "--Nexus:Meety:PublicUrl=https://meet.test", "--Nexus:Meety:ApiKey=key",
         $"--Nexus:Proxy:TrustedNetworks:0={network}"]));

    private static async Task<HttpStatusCode> SignInFromAsync(RunningServer server, string forwardedFor)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, new Uri("/api/v1/devices", UriKind.Relative))
        {
            Content = new StringContent("""{"code":"AAAA-BBBB-CCCC","deviceName":"x"}""", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        using HttpResponseMessage answer = await server.Client.SendAsync(request, Cancelled);
        return answer.StatusCode;
    }

    private static async Task<(string? Text, HttpResponseMessage Answer)> GetAsync(HttpClient through, string path)
    {
        HttpResponseMessage answer = await through.GetAsync(new Uri(path, UriKind.Relative), Cancelled);
        return (await answer.Content.ReadAsStringAsync(Cancelled), answer);
    }

    private async Task<RunningServer> StartWithPagesAsync(params (string Name, string Value)[] settings)
    {
        foreach ((string path, string content) in ((string, string)[])
            [("client/index.html", "the client"), ("client/assets/client-1.js", "client()"), ("admin/index.html", "the administration"), ("admin/assets/admin-1.js", "admin()"), ("secret.txt", "secret")])
        {
            string file = Path.Combine(_root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, content, Cancelled);
        }

        return await RunningServer.StartReadyAsync(
            await postgres.CreateDatabaseAsync(), arguments: [$"--webroot={_root}"],
            configure: builder => builder.Configuration.AddInMemoryCollection(settings.ToDictionary(setting => setting.Name, string? (setting) => setting.Value)));
    }
}
