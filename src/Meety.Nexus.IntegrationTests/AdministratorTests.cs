using System.Net;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Administration;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Administrators, their sessions, and what stays recorded of it.</summary>
public sealed class AdministratorTests(PostgresServer postgres)
{
    private readonly AdjustableClock _clock = new();

    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NewInstallation_LetsNobodyIn_UntilASetupLinkIsUsed_Once()
    {
        await using RunningServer server = await StartAsync();
        AdminPage page = new(server);
        foreach (string name in (string[])["root", "admin", "administrator", ""])
        {
            Assert.Equal(Problems.WrongPassword, (await page.SignInAsync(name, string.Empty)).Type);
        }

        string code = await AdminPage.NewLinkAsync(server, "create");
        Assert.Equal(Problems.WrongPassword, (await page.SignInAsync("root", string.Empty)).Type); // No password yet.
        Assert.Contains("setup link until", (await server.CommandAsync("admin", "list")).Output, StringComparison.Ordinal);
        Assert.Equal(Problems.InvalidPassword, (await page.SetupAsync(code, "too short")).Type);

        AdminPage.Answer answer = await page.SetupAsync(code);
        Assert.Equal((HttpStatusCode.Created, "root"), (answer.Status, answer.Body.GetProperty("name").GetString()));
        Assert.Matches("^__Host-nexus-admin=[A-Za-z0-9_-]{43}; path=/; secure; samesite=strict; httponly$", answer.SetCookie);
        Assert.Equal(HttpStatusCode.OK, (await page.GetAsync("session")).Status);
        Assert.Equal(Problems.CodeNotValid, (await new AdminPage(server).SetupAsync(code)).Type);

        Assert.Equal(HttpStatusCode.Created, (await new AdminPage(server).SignInAsync("ROOT", AdminPage.Password)).Status);
        Assert.Equal(1, (await server.CommandAsync("admin", "create", "Root")).ExitCode);
    }

    [Fact]
    public async Task SetupLink_EndsAfterHalfAnHour()
    {
        await using RunningServer server = await StartAsync();
        string code = await AdminPage.NewLinkAsync(server, "create");
        _clock.Forward(TimeSpan.FromMinutes(30));
        Assert.Equal(Problems.CodeNotValid, (await new AdminPage(server).SetupAsync(code)).Type);
        Assert.Contains("no password", (await server.CommandAsync("admin", "list")).Output, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Created, (await new AdminPage(server).SetupAsync(await AdminPage.NewLinkAsync(server, "reset"))).Status);
    }

    [Theory]
    [InlineData("reset")]
    [InlineData("remove")]
    public async Task ResetOrRemoved_EndsAllSessionsOfThatPerson_AndThePassword(string command)
    {
        await using RunningServer server = await StartAsync();
        AdminPage first = await AdminPage.SignInAsync(server);
        AdminPage second = new(server);
        await second.SignInAsync("root", AdminPage.Password);
        AdminPage other = await AdminPage.SignInAsync(server, "other");

        Assert.Equal(0, (await server.CommandAsync("admin", command, "root")).ExitCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await first.GetAsync("session")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("session")).Status);
        Assert.Equal(Problems.WrongPassword, (await second.SignInAsync("root", AdminPage.Password)).Type);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("session")).Status);
    }

    [Fact]
    public async Task Session_EndsWithoutAPerson_AndAfterTwelveHoursInAnyCase()
    {
        await using RunningServer server = await StartAsync();
        AdminPage page = await AdminPage.SignInAsync(server);
        DateTimeOffset began = _clock.GetUtcNow();

        // A page that only asks for news does not keep it alive.
        _clock.Forward(TimeSpan.FromMinutes(20));
        AdminPage.Answer answer = await page.GetAsync("session");
        Assert.Equal(began + TimeSpan.FromMinutes(30), answer.SessionEnds!.Value, TimeSpan.FromSeconds(10));
        answer = await page.GetAsync("session", byPerson: true);
        Assert.Equal(began + TimeSpan.FromMinutes(50), answer.SessionEnds!.Value, TimeSpan.FromSeconds(10));
        _clock.Forward(TimeSpan.FromMinutes(25));
        Assert.Equal(HttpStatusCode.OK, (await page.GetAsync("session")).Status);
        _clock.Forward(TimeSpan.FromMinutes(6));
        Assert.Equal(HttpStatusCode.Unauthorized, (await page.GetAsync("session", byPerson: true)).Status);

        await page.SignInAsync("root", AdminPage.Password);
        began = _clock.GetUtcNow();
        for (int round = 0; round < 28; round++) // 11 hours 40 minutes
        {
            _clock.Forward(TimeSpan.FromMinutes(25));
            answer = await page.GetAsync("session", byPerson: true);
            Assert.Equal(HttpStatusCode.OK, answer.Status);
        }

        Assert.Equal(began + TimeSpan.FromHours(12), answer.SessionEnds!.Value, TimeSpan.FromSeconds(10));
        _clock.Forward(TimeSpan.FromMinutes(21));
        Assert.Equal(HttpStatusCode.Unauthorized, (await page.GetAsync("session", byPerson: true)).Status);

        await server.Services.GetRequiredService<AdminSessions>().DeleteEndedAsync(Cancelled);
        Assert.Equal(0, await CountAsync(server, database => database.AdminSessions));
    }

    [Fact]
    public async Task SigningOut_EndsOnlyThisSession()
    {
        await using RunningServer server = await StartAsync();
        AdminPage page = await AdminPage.SignInAsync(server);
        AdminPage other = new(server);
        await other.SignInAsync("root", AdminPage.Password);
        string cookie = page.Cookie!;
        Assert.Equal(HttpStatusCode.NoContent, (await page.SendAsync(HttpMethod.Delete, "session")).Status);
        Assert.Equal("__Host-nexus-admin=", page.Cookie);
        page.Cookie = cookie;
        Assert.Equal(HttpStatusCode.Unauthorized, (await page.GetAsync("session")).Status);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("session")).Status);
    }

    [Fact]
    public async Task Password_IsNeededAgainForDangerousThings_AndChangingItEndsOtherSessions()
    {
        await using RunningServer server = await StartAsync();
        AdminPage page = await AdminPage.SignInAsync(server);
        AdminPage other = new(server);
        await other.SignInAsync("root", AdminPage.Password);
        Guid user = (await page.SendAsync(HttpMethod.Post, "users", new { loginName = "alice" })).Body.GetProperty("id").GetGuid();

        _clock.Forward(TimeSpan.FromMinutes(10));
        Assert.Equal((HttpStatusCode.Forbidden, Problems.ConfirmationRequired), Short(await page.SendAsync(HttpMethod.Delete, $"users/{user}")));
        Assert.Equal((HttpStatusCode.Forbidden, Problems.ConfirmationRequired), Short(await page.SendAsync(HttpMethod.Post, $"users/{user}/code")));
        Assert.Equal((HttpStatusCode.Forbidden, Problems.ConfirmationRequired), Short(await page.SendAsync(HttpMethod.Put, "me/password", new { password = "another long one" })));
        Assert.Equal(HttpStatusCode.OK, (await page.GetAsync($"users/{user}")).Status);
        Assert.Equal((HttpStatusCode.BadRequest, Problems.WrongPassword), Short(await page.SendAsync(HttpMethod.Post, "session/confirmation", new { password = "wrong" })));
        Assert.Equal(HttpStatusCode.Forbidden, (await page.SendAsync(HttpMethod.Delete, $"users/{user}")).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await page.SendAsync(HttpMethod.Post, "session/confirmation", new { password = AdminPage.Password })).Status);

        Assert.Equal(HttpStatusCode.Created, (await page.SendAsync(HttpMethod.Post, $"users/{user}/code")).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await page.SendAsync(HttpMethod.Delete, $"users/{user}")).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await page.SendAsync(HttpMethod.Put, "me/password", new { password = "another long one" })).Status);
        Assert.Equal(HttpStatusCode.OK, (await page.GetAsync("session")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync("session")).Status);
        Assert.Equal(Problems.WrongPassword, (await other.SignInAsync("root", AdminPage.Password)).Type);
        Assert.Equal(HttpStatusCode.Created, (await other.SignInAsync("root", "another long one")).Status);
    }

    /// <summary>The page had shown a button, but the session has ended since.</summary>
    [Fact]
    public async Task SessionThatEndsDuringAChange_RefusesIt()
    {
        await using RunningServer server = await StartAsync();
        AdminPage page = await AdminPage.SignInAsync(server);
        string token = page.Cookie!.Split('=')[1];
        SignedInAdministrator who = (await server.Services.GetRequiredService<AdminSessions>().FindAsync(token, true, Cancelled))!;
        await server.CommandAsync("admin", "reset", "root");
        await Assert.ThrowsAsync<SignedOutException>(() =>
            server.Services.GetRequiredService<UserAdministration>().CreateAsync(who.Actor, "alice", "Alice", null, Cancelled));
        Assert.Equal(0, await CountAsync(server, database => database.Users));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData(RunningServer.Origin)]
    [InlineData("http://admin.test")]
    [InlineData("https://admin.test:8443")]
    public async Task ChangeFromAnotherPage_IsRefused(string? origin)
    {
        await using RunningServer server = await StartAsync();
        AdminPage page = await AdminPage.SignInAsync(server);
        Assert.Equal((HttpStatusCode.Forbidden, Problems.ForeignOrigin), Short(await page.SendAsync(HttpMethod.Post, "users", new { loginName = "alice" }, origin: origin)));
        Assert.Equal((HttpStatusCode.Forbidden, Problems.ForeignOrigin), Short(
            await page.SendAsync(HttpMethod.Post, "session", new { name = "root", password = AdminPage.Password }, origin: origin)));
        Assert.Equal(0, await CountAsync(server, database => database.Users));
    }

    [Fact]
    public async Task Attempts_AreLimited_PerAddress_AndRecorded()
    {
        await using RunningServer server = await StartAsync();
        AdminPage page = await AdminPage.SignInAsync(server); // One attempt already.
        for (int attempt = 0; attempt < 9; attempt++)
        {
            Assert.Equal(Problems.WrongPassword, (await page.SignInAsync(attempt % 2 == 0 ? "root" : "nobody", "wrong")).Type);
        }

        Assert.Equal((HttpStatusCode.TooManyRequests, Problems.TooManyRequests), Short(await page.SignInAsync("root", AdminPage.Password)));
        await using AsyncServiceScope scope = server.Services.CreateAsyncScope();
        await using NexusDbContext database = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<NexusDbContext>>().CreateDbContextAsync(Cancelled);
        AuditRecord[] refused = await database.AuditRecords.Where(record => !record.Succeeded).ToArrayAsync(Cancelled);
        Guid root = await database.Administrators.Select(row => row.Id).SingleAsync(Cancelled);
        Assert.Equal(9, refused.Length);
        Assert.All(refused, record => Assert.Equal((AuditAction.SignIn, null), (record.Action, record.AdministratorId)));
        Assert.Equal(5, refused.Count(record => record.SubjectId == root));
        Assert.Equal(
            [AuditAction.CreateAdministrator, AuditAction.Setup],
            await database.AuditRecords.Where(record => record.Succeeded).OrderBy(record => record.Id).Select(record => record.Action).ToArrayAsync(Cancelled));
    }

    [Fact]
    public async Task WithoutAnAddress_ThePortIsClosed_AndNobodyGetsALink()
    {
        await using RunningServer server = await RunningServer.StartReadyAsync(
            await postgres.CreateDatabaseAsync(), configure: builder => builder.Configuration.AddInMemoryCollection([new("Nexus:Admin:PublicBaseUrl", "")]));
        await Assert.ThrowsAsync<HttpRequestException>(() => server.Admin.GetAsync(new Uri("/admin/v1/session", UriKind.Relative), Cancelled));
        (int exitCode, _, string error) = await server.CommandAsync("admin", "create", "root");
        Assert.Equal((1, "Nexus Admin is switched off. Set Nexus:Admin:PublicBaseUrl first."), (exitCode, error.Trim()));
        await server.CreateUserAsync("alice"); // The other commands work.
    }

    private static (HttpStatusCode Status, string? Type) Short(AdminPage.Answer answer) => (answer.Status, answer.Type);

    private static async Task<int> CountAsync<T>(RunningServer server, Func<NexusDbContext, DbSet<T>> table) where T : class
    {
        await using NexusDbContext database = await server.Services.GetRequiredService<IDbContextFactory<NexusDbContext>>().CreateDbContextAsync(Cancelled);
        return await table(database).CountAsync(Cancelled);
    }

    private async Task<RunningServer> StartAsync() => await RunningServer.StartReadyAsync(
        await postgres.CreateDatabaseAsync(), configure: builder => builder.Services.AddSingleton<TimeProvider>(_clock));
}
