using System.Net;
using System.Text;
using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Which endpoints exist where, and who may use them.</summary>
public sealed class EntranceTests(PostgresServer postgres)
{
    /// <summary>Everything that works without signing in. Adding to this list is a decision about
    /// security.</summary>
    private static readonly string[] OpenEndpoints =
    [
        "GET /version",
        "POST /api/v1/devices",
        "any /health/live",
        "any /health/ready",
    ];

    [Fact]
    public async Task Endpoints_WithoutSignIn_AreExactlyTheListedOnes()
    {
        await using RunningServer server = await StartAsync();
        RouteEndpoint[] endpoints = Endpoints(server);

        Assert.Equal(
            OpenEndpoints.Order(StringComparer.Ordinal),
            endpoints.Where(IsOpen).Select(Describe).Order(StringComparer.Ordinal));
        Assert.All(endpoints, endpoint => Assert.NotEqual(Entrance.None, endpoint.Metadata.GetMetadata<EntranceMetadata>()?.Entrance ?? Entrance.None));
    }

    [Fact]
    public async Task EveryOtherEndpoint_RefusesWithoutSignIn_AndExistsOnlyAtItsEntrance()
    {
        await using RunningServer server = await StartAsync();
        using HttpClient local = server.LocalClient();
        string token = await server.SignInAsync("alice");
        RouteEndpoint[] closed = [.. Endpoints(server).Where(endpoint => !IsOpen(endpoint))];
        Assert.NotEmpty(closed);

        foreach (RouteEndpoint endpoint in closed)
        {
            HttpMethod method = new(endpoint.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods[0]);
            string path = endpoint.RoutePattern.RawText!.Replace("{id:guid}", Guid.NewGuid().ToString(), StringComparison.Ordinal)
                .Replace("{deviceId:guid}", Guid.NewGuid().ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain('{', path);
            if (endpoint.Metadata.GetRequiredMetadata<EntranceMetadata>().Entrance == Entrance.Client)
            {
                foreach (string? wrong in (string?[])[null, "wrong", new string('A', 43)])
                {
                    Accounts.Answer refused = await server.SendAsync(method, path, token: wrong);
                    Assert.Equal((HttpStatusCode.Unauthorized, Problems.SignInRequired), (refused.Status, refused.Type));
                    Assert.True(refused.Headers.CacheControl?.NoStore);
                }

                Assert.Equal(HttpStatusCode.NotFound, (await server.SendAsync(method, path, token: token, through: local)).Status);
            }
            else
            {
                // Also somebody who is signed in does not learn that administration exists.
                Accounts.Answer hidden = await server.SendAsync(method, path, token: token);
                Accounts.Answer unknown = await server.SendAsync(method, "/admin/v1/nothing", token: token);
                Assert.Equal((HttpStatusCode.NotFound, unknown.Type), (hidden.Status, hidden.Type));
                Assert.NotEqual(HttpStatusCode.NotFound, (await server.SendAsync(method, "/admin/v1/users?loginName=x", method == HttpMethod.Post ? new { } : null, through: local)).Status);
            }
        }
    }

    [Fact]
    public async Task Endpoint_WithoutARule_DoesNotExist()
    {
        await using RunningServer server = await StartAsync(app =>
        {
            app.MapGet("/test/no-rule", () => "secret");
            app.MapGet("/test/no-entrance", () => "secret").AllowAnonymous();
            app.MapGet("/test/nobody-named", () => "secret").At(Entrance.Client);
            app.MapGet("/test/complete", () => "open").At(Entrance.Client).AllowAnonymous();
        });

        Assert.Equal(HttpStatusCode.NotFound, await server.StatusAsync("/test/no-rule"));
        Assert.Equal(HttpStatusCode.NotFound, await server.StatusAsync("/test/no-entrance"));
        Assert.Equal(HttpStatusCode.NotFound, await server.StatusAsync("/test/nobody-named"));
        Assert.Equal(HttpStatusCode.OK, await server.StatusAsync("/test/complete"));
    }

    [Fact]
    public async Task EveryAnswer_ForbidsStoring_AlsoErrors()
    {
        await using RunningServer server = await StartAsync(app =>
            app.MapGet("/test/crash", string () => throw new InvalidOperationException("secret")).At(Entrance.Client).AllowAnonymous());
        string token = await server.SignInAsync("alice");
        (HttpStatusCode Expected, HttpMethod Method, string Path, object? Content)[] requests =
        [
            (HttpStatusCode.OK, HttpMethod.Get, "/api/v1/me", null),
            (HttpStatusCode.OK, HttpMethod.Get, "/api/v1/users?search=bob", null),
            (HttpStatusCode.OK, HttpMethod.Get, "/health/live", null),
            (HttpStatusCode.OK, HttpMethod.Get, "/health/ready", null),
            (HttpStatusCode.OK, HttpMethod.Get, "/version", null),
            (HttpStatusCode.BadRequest, HttpMethod.Get, "/api/v1/users", null),
            (HttpStatusCode.BadRequest, HttpMethod.Post, "/api/v1/devices", new StringContent("{", Encoding.UTF8, "application/json")),
            (HttpStatusCode.UnsupportedMediaType, HttpMethod.Post, "/api/v1/devices", new StringContent("code=x", Encoding.UTF8, "text/plain")),
            (HttpStatusCode.RequestEntityTooLarge, HttpMethod.Post, "/api/v1/devices", new { code = new string('x', 20_000) }),
            (HttpStatusCode.MethodNotAllowed, HttpMethod.Delete, "/api/v1/me", null),
            (HttpStatusCode.NotFound, HttpMethod.Get, "/api/v1/nothing", null),
            (HttpStatusCode.NotFound, HttpMethod.Delete, "/admin/v1/users", null),
            (HttpStatusCode.NotFound, HttpMethod.Post, "/admin/v1/users", new StringContent("x", Encoding.UTF8, "text/plain")),
            (HttpStatusCode.InternalServerError, HttpMethod.Get, "/test/crash", null),
        ];

        foreach ((HttpStatusCode expected, HttpMethod method, string path, object? content) in requests)
        {
            Accounts.Answer answer = await server.SendAsync(method, path, content, token);
            Assert.True(expected == answer.Status, $"{method} {path}: {answer.Status}");
            Assert.True(answer.Headers.CacheControl?.NoStore, $"{method} {path} may be stored.");
            Assert.DoesNotContain("secret", answer.Body.ToString(), StringComparison.Ordinal);
        }
    }

    private static bool IsOpen(Endpoint endpoint) => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;

    private static RouteEndpoint[] Endpoints(RunningServer server) =>
        [.. server.Services.GetRequiredService<EndpointDataSource>().Endpoints.Cast<RouteEndpoint>()];

    private static string Describe(RouteEndpoint endpoint) =>
        $"{string.Join(',', endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["any"])} {endpoint.RoutePattern.RawText}";

    private async Task<RunningServer> StartAsync(Action<WebApplication>? map = null)
    {
        RunningServer server = await RunningServer.StartAsync(await postgres.CreateDatabaseAsync(), map: map);
        await server.UntilAsync(() => server.Owner.Current is not null);
        return server;
    }
}
