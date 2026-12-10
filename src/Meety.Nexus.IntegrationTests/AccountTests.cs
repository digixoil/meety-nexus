using System.Collections.Concurrent;
using System.Net;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Creating users, signing in devices with a code, and finding others.</summary>
public sealed class AccountTests(PostgresServer postgres)
{
    private const string Cookie = "__Host-nexus-device";

    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Program_SignsInWithACode_AndFindsOthers()
    {
        await using RunningServer server = await StartAsync();
        await server.CreateUserAsync("bob", "Bob Berg");
        string token = await server.SignInAsync("alice", "Alice Ahl");

        Accounts.Answer me = await server.SendAsync(HttpMethod.Get, "/api/v1/me", token: token);
        Assert.Equal("Alice Ahl", me.Body.GetProperty("user").GetProperty("displayName").GetString());
        Assert.Equal("Test device", me.Body.GetProperty("device").GetProperty("name").GetString());
        Assert.False(me.Body.TryGetProperty("token", out _));
        Assert.False(me.Headers.Contains("Set-Cookie"));
        Assert.Equal(["Bob Berg"], await SearchAsync(server, token, "berg"));
    }

    [Fact]
    public async Task Browser_GetsACookieItsPagesCannotRead()
    {
        await using RunningServer server = await StartAsync();
        await server.CreateUserAsync("alice");
        Accounts.Answer enrolled = await server.EnrolAsync(await server.CreateCodeAsync("alice"), origin: RunningServer.Origin);

        Assert.Equal(HttpStatusCode.Created, enrolled.Status);
        Assert.False(enrolled.Body.TryGetProperty("token", out _));
        string[] parts = Assert.Single(enrolled.Headers.GetValues("Set-Cookie")).Split("; ");
        Assert.StartsWith($"{Cookie}=", parts[0], StringComparison.Ordinal);
        Assert.Equal(["httponly", "max-age=34560000", "path=/", "samesite=strict", "secure"], parts[1..].Order(StringComparer.Ordinal));

        // Opening the client starts the cookie's time anew.
        Accounts.Answer me = await server.SendAsync(HttpMethod.Get, "/api/v1/me", cookie: parts[0]);
        Assert.Equal(HttpStatusCode.OK, me.Status);
        Assert.StartsWith(parts[0], Assert.Single(me.Headers.GetValues("Set-Cookie")), StringComparison.Ordinal);

        // With a header, the cookie does not count.
        Assert.Equal(HttpStatusCode.Unauthorized, (await server.SendAsync(HttpMethod.Get, "/api/v1/me", token: "wrong", cookie: parts[0])).Status);
    }

    [Theory]
    [InlineData("https://evil.test")]
    [InlineData("http://nexus.test")]
    [InlineData("https://nexus.test:8443")]
    [InlineData("https://nexus.test.evil.test")]
    [InlineData("null")]
    public async Task Change_FromAnotherPage_IsRefused_AndTheCodeStaysValid(string origin)
    {
        await using RunningServer server = await StartAsync();
        await server.CreateUserAsync("alice");
        string code = await server.CreateCodeAsync("alice");

        Accounts.Answer refused = await server.EnrolAsync(code, origin: origin);
        Assert.Equal((HttpStatusCode.Forbidden, Problems.ForeignOrigin), (refused.Status, refused.Type));

        // A cookie without any origin is not a browser's own page either.
        refused = await server.EnrolAsync(code, cookie: $"{Cookie}=anything");
        Assert.Equal((HttpStatusCode.Forbidden, Problems.ForeignOrigin), (refused.Status, refused.Type));
        Assert.Equal(HttpStatusCode.Created, (await server.EnrolAsync(code)).Status);
    }

    [Fact]
    public async Task Code_UnknownUsedReplacedExpiredOrOfADisabledUser_GetsTheSameAnswer()
    {
        AdjustableClock clock = new();
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await StartAsync(connection, builder => builder.Services.AddSingleton<TimeProvider>(clock));
        foreach (string user in (string[])["used", "replaced", "expired", "late", "disabled"])
        {
            await server.CreateUserAsync(user);
        }

        string used = await server.CreateCodeAsync("used");
        Assert.Equal(HttpStatusCode.Created, (await server.EnrolAsync(used)).Status);
        string replaced = await server.CreateCodeAsync("replaced");
        string replacement = await server.CreateCodeAsync("replaced");
        string disabled = await server.CreateCodeAsync("disabled");
        await PostgresServer.ExecuteAsync(connection, "UPDATE users SET disabled = true WHERE login_key = 'disabled'");
        string expired = await server.CreateCodeAsync("expired");
        string late = await server.CreateCodeAsync("late");

        clock.Forward(TimeSpan.FromHours(24) - TimeSpan.FromMinutes(1));
        Assert.Equal(HttpStatusCode.Created, (await server.EnrolAsync(late)).Status);
        clock.Forward(TimeSpan.FromMinutes(1));

        HashSet<string> answers = [];
        foreach (string code in (string[])[used, replaced, disabled, expired, "0000-0000-0000", "too short", string.Empty])
        {
            Accounts.Answer refused = await server.EnrolAsync(code);
            Assert.Equal(Problems.CodeNotValid, refused.Type);
            answers.Add($"{refused.Status} {refused.Type} {refused.Body.GetProperty("title")}");
        }

        Assert.Single(answers);
        Assert.Equal(Problems.CodeNotValid, (await server.EnrolAsync(replacement)).Type); // also a day old by now
        Assert.Equal(2, await PostgresServer.ReadAsync<long>(connection, "SELECT count(*) FROM devices"));
    }

    [Fact]
    public async Task Code_UsedByManyDevicesAtOnce_SignsInOne()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await StartAsync(connection, More("EnrolmentsPerMinute"));
        await server.CreateUserAsync("alice");

        for (int round = 1; round <= 5; round++)
        {
            string code = await server.CreateCodeAsync("alice");
            Accounts.Answer[] answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => server.EnrolAsync(code)));
            Assert.Single(answers, answer => answer.Status == HttpStatusCode.Created);
            Assert.Equal(7, answers.Count(answer => answer.Type == Problems.CodeNotValid));
            Assert.Equal(round, await PostgresServer.ReadAsync<long>(connection, "SELECT count(*) FROM devices"));
        }
    }

    [Fact]
    public async Task Enrolment_WhileSignedIn_IsRefused_AndTheCodeStaysValid()
    {
        await using RunningServer server = await StartAsync();
        await server.CreateUserAsync("alice");
        string cookie = Assert.Single((await server.EnrolAsync(await server.CreateCodeAsync("alice"), origin: RunningServer.Origin)).Headers.GetValues("Set-Cookie")).Split(';')[0];
        string code = await server.CreateCodeAsync("alice");

        Accounts.Answer refused = await server.EnrolAsync(code, origin: RunningServer.Origin, cookie: cookie);
        Assert.Equal((HttpStatusCode.Conflict, Problems.AlreadySignedIn), (refused.Status, refused.Type));
        Assert.Equal(Problems.InvalidName, (await server.EnrolAsync(code, device: " ")).Type);
        Assert.Equal(HttpStatusCode.Created, (await server.EnrolAsync(code)).Status);
    }

    [Fact]
    public async Task DisabledUser_CannotUseADevice_OrGetACode()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await StartAsync(connection);
        string token = await server.SignInAsync("alice");
        await PostgresServer.ExecuteAsync(connection, "UPDATE users SET disabled = true");

        Assert.Equal(HttpStatusCode.Unauthorized, (await server.SendAsync(HttpMethod.Get, "/api/v1/me", token: token)).Status);
        (int exitCode, string output, string error) = await server.CommandAsync("code", "create", "alice");
        Assert.Equal((1, string.Empty, "This user is disabled."), (exitCode, output, error.Trim()));
    }

    [Fact]
    public async Task Commands_ExplainWhatIsWrong()
    {
        await using RunningServer server = await StartAsync();
        await server.CreateUserAsync("Alice");

        Assert.Equal("This login name is taken.", (await server.CommandAsync("user", "create", "aLICE")).Error.Trim());
        Assert.Equal(Names.LoginNameRule, (await server.CommandAsync("user", "create", "a b")).Error.Trim());
        Assert.Contains("1 to 64", (await server.CommandAsync("user", "create", "bob", "--name", " ")).Error, StringComparison.Ordinal);
        Assert.Equal("There is no such user.", (await server.CommandAsync("code", "create", "nobody")).Error.Trim());
        Assert.StartsWith("Usage:", (await server.CommandAsync("user")).Error, StringComparison.Ordinal);

        (int exitCode, string output, _) = await server.CommandAsync("code", "create", "alice");
        Assert.Equal(0, exitCode);
        Assert.Contains($"{RunningServer.Origin}/#code=", output, StringComparison.Ordinal);

        await using StringWriter error = new();
        Assert.Equal(1, await Server.AdminApi.CommandLine.RunAsync(["user", "create", "x1"], "/nowhere/admin.sock", TextWriter.Null, error));
        Assert.Contains("No answer", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_ShowsOthersWhoAreActive_AndTakesSignsLiterally()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await StartAsync(connection);
        string token = await server.SignInAsync("alice", "Alice A_B%");
        await server.CreateUserAsync("carl", "Örjan C\\D");
        await server.CreateUserAsync("gone", "Örjan Gone");
        await server.CreateUserAsync("axb", "Plain");
        await PostgresServer.ExecuteAsync(connection, "UPDATE users SET disabled = true WHERE login_key = 'gone'");

        Assert.Equal(["Örjan C\\D"], await SearchAsync(server, token, "öRJ"));
        Assert.Equal(["Örjan C\\D"], await SearchAsync(server, token, "CARL"));
        Assert.Equal(["Örjan C\\D"], await SearchAsync(server, token, "c\\d"));
        Assert.Empty(await SearchAsync(server, token, "a_b"));
        Assert.Empty(await SearchAsync(server, token, "%%"));
        Assert.Empty(await SearchAsync(server, token, "alice"));
        Assert.Equal(Problems.InvalidSearch, (await server.SendAsync(HttpMethod.Get, "/api/v1/users?search=%20a%20", token: token)).Type);

        await PostgresServer.ExecuteAsync(connection,
            "INSERT INTO users (id, login_name, login_key, display_name, disabled, revision, created_at) SELECT gen_random_uuid(), 'm' || n, 'm' || n, 'Many ' || n, false, 0, now() FROM generate_series(1, 30) n");
        Assert.Equal(AccountService.MaxSearchResults, (await SearchAsync(server, token, "many")).Length);
    }

    [Fact]
    public async Task Limits_StopGuessing_ForEachUserAlone()
    {
        await using RunningServer server = await StartAsync(configure: builder => builder.Configuration.AddInMemoryCollection(
            [new("Nexus:Accounts:EnrolmentsPerMinute", "4"), new("Nexus:Accounts:SearchesPerMinute", "3")]));
        string alice = await server.SignInAsync("alice");
        string bob = await server.SignInAsync("bob");

        for (int attempt = 0; attempt < 2; attempt++)
        {
            Assert.Equal(Problems.CodeNotValid, (await server.EnrolAsync("0000-0000-0000")).Type);
        }

        Accounts.Answer refused = await server.EnrolAsync("0000-0000-0000");
        Assert.Equal((HttpStatusCode.TooManyRequests, Problems.TooManyRequests), (refused.Status, refused.Type));
        Assert.True(refused.Headers.RetryAfter?.Delta > TimeSpan.Zero);

        for (int attempt = 0; attempt < 3; attempt++)
        {
            Assert.Empty(await SearchAsync(server, alice, "nobody"));
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await server.SendAsync(HttpMethod.Get, "/api/v1/users?search=nobody", token: alice)).Status);
        Assert.Empty(await SearchAsync(server, bob, "nobody"));
    }

    [Fact]
    public async Task DatabaseAway_AnswersThatItIsNotAvailable()
    {
        CuttingProxy proxy = new(await postgres.CreateDatabaseAsync());
        await using RunningServer server = await StartAsync(proxy.ConnectionString);
        string token = await server.SignInAsync("alice");
        await proxy.DisposeAsync();

        Accounts.Answer read = await server.SendAsync(HttpMethod.Get, "/api/v1/me", token: token);
        Assert.Equal((HttpStatusCode.ServiceUnavailable, Problems.Unavailable), (read.Status, read.Type));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await server.EnrolAsync("0000-0000-0000")).Status);
    }

    [Fact]
    public async Task Secrets_AppearNeitherInTheDatabaseNorInTheLog()
    {
        ConcurrentQueue<string> log = [];
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await StartAsync(connection, builder =>
        {
            builder.Logging.SetMinimumLevel(LogLevel.Information).AddProvider(new Collector(log));
        });
        string token = await server.SignInAsync("alice", "Alice Ahl");
        string code = await server.CreateCodeAsync("alice");
        await SearchAsync(server, token, "searched");

        string stored = await PostgresServer.ReadAsync<string>(connection,
            "SELECT concat((SELECT json_agg(u) FROM users u), (SELECT json_agg(d) FROM devices d), (SELECT json_agg(c) FROM codes c))");
        Assert.Contains("Alice Ahl", stored, StringComparison.Ordinal);
        string written = string.Join('\n', log);
        Assert.Contains("signed in for user", written, StringComparison.Ordinal);
        foreach (string secret in (string[])[token, code, code.Replace("-", "", StringComparison.Ordinal)])
        {
            Assert.DoesNotContain(secret, stored, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, written, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("Ahl", written, StringComparison.Ordinal);
        Assert.DoesNotContain("searched", written, StringComparison.Ordinal);
    }

    private static Action<WebApplicationBuilder> More(string limit) => builder =>
        builder.Configuration.AddInMemoryCollection([new($"Nexus:Accounts:{limit}", "1000")]);

    private static async Task<string[]> SearchAsync(RunningServer server, string token, string text)
    {
        Accounts.Answer found = await server.SendAsync(HttpMethod.Get, $"/api/v1/users?search={Uri.EscapeDataString(text)}", token: token);
        Assert.Equal(HttpStatusCode.OK, found.Status);
        return [.. found.Body.GetProperty("users").EnumerateArray().Select(user => user.GetProperty("displayName").GetString()!)];
    }

    private async Task<RunningServer> StartAsync(string? connection = null, Action<WebApplicationBuilder>? configure = null) =>
        await RunningServer.StartReadyAsync(connection ?? await postgres.CreateDatabaseAsync(), configure: configure);

    private sealed class Collector(ConcurrentQueue<string> lines) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Enqueue($"{formatter(state, exception)} {exception}");

        public void Dispose()
        {
        }
    }
}
