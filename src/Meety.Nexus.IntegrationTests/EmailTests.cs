using System.Net;
using System.Text.Json;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Mail;
using Microsoft.Extensions.DependencyInjection;

namespace Meety.Nexus.IntegrationTests;

/// <summary>E-mail addresses of users, the mails, and signing in with a code from a mail.</summary>
public sealed class EmailTests(PostgresServer postgres)
{
    private const string Alice = "Alice@example.test";
    private const string Bob = "bob@example.test";

    [Fact]
    public async Task Address_CountsAfterTheCode_AndTheOneFromBeforeIsTold()
    {
        await using FakeMailServer mail = new();
        await using Scene scene = await SceneAsync(mail);
        Assert.Equal((null, null), await EmailAsync(scene.Alice));
        await ConfirmAsync(scene.Alice, mail, Alice, waiting: true);
        Assert.Equal((Alice, null), await EmailAsync(scene.Alice));

        // One that is not wanted after all leaves the first one alone, also if it is withdrawn twice.
        await RequestAsync(scene.Alice, "a.typo@example.test");
        string unwanted = await mail.CodeAsync("a.typo@example.test");
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync("/api/v1/account/email/confirmation")).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync("/api/v1/account/email/confirmation")).Status);
        Assert.Equal((Alice, null), await EmailAsync(scene.Alice));
        Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await EnterAsync(scene.Alice, unwanted)));

        // Another one: until it is confirmed, the first one stays.
        Assert.Equal(HttpStatusCode.Accepted, (await RequestAsync(scene.Alice, "a.new@example.test")).Status);
        Assert.Equal((Alice, "a.new@example.test"), await EmailAsync(scene.Alice));
        string code = await mail.CodeAsync("a.new@example.test");
        Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await EnterAsync(scene.Bob, code))); // Not his.
        Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await scene.Server.EnrolAsync(code))); // Not for signing in.
        Assert.Equal(HttpStatusCode.NoContent, (await EnterAsync(scene.Alice, code)).Status);
        Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await EnterAsync(scene.Alice, code))); // Once.
        Assert.Contains("no longer belongs", await mail.MailAsync(Alice, 2), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync("/api/v1/account/email")).Status);
        Assert.Equal((null, null), await EmailAsync(scene.Alice));
        Assert.Contains("no longer belongs", await mail.MailAsync("a.new@example.test", 2), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Address_OfSomebodyElse_IsToldOnlyToWhoeverHasTheMailbox()
    {
        await using FakeMailServer mail = new();
        await using Scene scene = await SceneAsync(mail);
        await ConfirmAsync(scene.Alice, mail, Alice);
        Assert.Equal(HttpStatusCode.Accepted, (await RequestAsync(scene.Bob, Alice.ToUpperInvariant())).Status); // As for every address.
        Assert.Equal((HttpStatusCode.Conflict, Problems.EmailTaken), Short(await EnterAsync(scene.Bob, await mail.CodeAsync(Alice.ToUpperInvariant()))));
        Assert.Equal((null, Alice.ToUpperInvariant()), await EmailAsync(scene.Bob));

        // Nobody finds others by their address, or sees it.
        Assert.Empty((await scene.Bob.GetAsync("/api/v1/users?search=example.test")).Body.GetProperty("users").EnumerateArray());
        Assert.DoesNotContain("example.test", (await scene.Bob.GetAsync("/api/v1/users?search=alice")).Body.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Address_ConfirmedByTwoAtOnce_BelongsToOne()
    {
        await using FakeMailServer mail = new();
        await using Scene scene = await SceneAsync(mail);
        await RequestAsync(scene.Alice, Alice);
        string first = await mail.CodeAsync(Alice);
        await RequestAsync(scene.Bob, Alice);
        string second = await mail.CodeAsync(Alice, 2);

        Accounts.Answer[] answers = await Task.WhenAll(EnterAsync(scene.Alice, first), EnterAsync(scene.Bob, second));

        Assert.Single(answers, answer => (int)answer.Status < 300);
        Assert.Single(answers, answer => Short(answer) == (HttpStatusCode.Conflict, Problems.EmailTaken));
    }

    [Theory]
    [InlineData("")]
    [InlineData("alice")]
    [InlineData("alice@example")]
    [InlineData("alice@example.test, bob@example.test")]
    [InlineData("alice@example.test\r\nBcc: bob@example.test")]
    [InlineData("Alice <alice@example.test>")]
    public async Task WhatIsNoAddress_IsRefused(string text)
    {
        await using FakeMailServer mail = new();
        await using Scene scene = await SceneAsync(mail);
        Assert.Equal((HttpStatusCode.BadRequest, Problems.InvalidEmail), Short(await RequestAsync(scene.Alice, text)));
        Assert.Equal((HttpStatusCode.BadRequest, Problems.InvalidEmail), Short(await AskAsync(scene, text)));
        Assert.Empty(mail.Mails);
    }

    [Fact]
    public async Task SignIn_ByEmail_WorksOnce_AndLeavesTheCodeOfTheOperatorAlone()
    {
        await using FakeMailServer mail = new();
        await using Scene scene = await SceneAsync(mail);
        await ConfirmAsync(scene.Alice, mail, Alice);
        string operators = await scene.Server.CreateCodeAsync("alice");

        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(scene, " alice@EXAMPLE.test ")).Status);
        string first = await mail.CodeAsync(Alice, 2);
        Assert.Contains($"{RunningServer.Origin}/#code={first}", await mail.MailAsync(Alice, 2), StringComparison.Ordinal);

        // A second one, perhaps asked for by a stranger, does not take the first one away.
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(scene, Alice)).Status);
        string second = await mail.CodeAsync(Alice, 3);
        Accounts.Answer signedIn = await scene.Server.EnrolAsync(first, "Laptop");
        Assert.Equal(HttpStatusCode.Created, signedIn.Status);
        Assert.Equal(scene.Alice.User, signedIn.Body.GetProperty("user").GetProperty("id").GetGuid());
        foreach (string used in (string[])[first, second])
        {
            Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await scene.Server.EnrolAsync(used)));
        }

        Assert.Equal(HttpStatusCode.Created, (await scene.Server.EnrolAsync(operators)).Status);
    }

    [Fact]
    public async Task SignIn_ByEmail_SaysNothingAboutWhoExists()
    {
        await using FakeMailServer mail = new();
        await using Scene scene = await SceneAsync(mail);
        await ConfirmAsync(scene.Alice, mail, Alice);
        await ConfirmAsync(scene.Bob, mail, Bob);
        Assert.Equal((0, string.Empty), await DoneAsync(scene, "user", "disable", "bob"));
        (Accounts.Answer known, Accounts.Answer unknown, Accounts.Answer disabled) =
            (await AskAsync(scene, Alice), await AskAsync(scene, "nobody@example.test"), await AskAsync(scene, Bob));
        Assert.All([known, unknown, disabled], answer => Assert.Equal((HttpStatusCode.Accepted, JsonValueKind.Undefined), (answer.Status, answer.Body.ValueKind)));

        // One after the other, so when a later one was sent, the others would have been too.
        await mail.MailAsync(Alice, 2);
        await AskAsync(scene, Alice);
        await mail.MailAsync(Alice, 3);
        Assert.Single(mail.Mails, sent => sent.To == Bob);
        Assert.DoesNotContain(mail.Mails, sent => sent.To == "nobody@example.test");
    }

    [Fact]
    public async Task CodesToSignIn_EndWithTime_WithTheAddress_AndWithTheDevices()
    {
        await using FakeMailServer mail = new();
        await using Scene scene = await SceneAsync(mail);
        await ConfirmAsync(scene.Alice, mail, Alice);
        await AskAsync(scene, Alice);
        string tooOld = await mail.CodeAsync(Alice, 2);
        scene.Clock.Forward(TimeSpan.FromMinutes(10));
        Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await scene.Server.EnrolAsync(tooOld)));

        await AskAsync(scene, Alice);
        string withoutAddress = await mail.CodeAsync(Alice, 3);
        await scene.Alice.DeleteAsync("/api/v1/account/email");
        Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await scene.Server.EnrolAsync(withoutAddress)));

        await ConfirmAsync(scene.Bob, mail, Bob);
        await AskAsync(scene, Bob);
        string withoutDevices = await mail.CodeAsync(Bob, 2);
        Assert.Equal((0, string.Empty), await DoneAsync(scene, "revoke-all", "--yes"));
        Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await scene.Server.EnrolAsync(withoutDevices)));
    }

    [Fact]
    public async Task Mailbox_IsNotFilled_WhoeverAsks()
    {
        await using FakeMailServer mail = new();
        await using Scene scene = await SceneAsync(mail);
        await ConfirmAsync(scene.Alice, mail, Alice);
        for (int i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(scene, Alice)).Status); // Nothing shows the limit.
        }

        Assert.Equal(HttpStatusCode.Accepted, (await RequestAsync(scene.Bob, Bob)).Status);
        Assert.Equal(HttpStatusCode.Accepted, (await RequestAsync(scene.Carol, Bob)).Status);
        Assert.Equal((HttpStatusCode.TooManyRequests, Problems.TooManyRequests), Short(await RequestAsync(scene.Bob, Bob)));
        await mail.MailAsync(Bob, 2);
        Assert.Equal(3, mail.Mails.Count(sent => sent.To == Alice)); // The confirmation and two.
    }

    [Fact]
    public async Task WithoutSettings_EverythingIsOff()
    {
        await using Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync());
        Assert.False((await scene.Alice.GetAsync("/api/v1/sign-in")).Body.GetProperty("byEmail").GetBoolean());
        JsonElement features = (await scene.Alice.GetAsync("/api/v1/account")).Body.GetProperty("features");
        Assert.Equal((false, false), (features.GetProperty("email").GetBoolean(), features.GetProperty("gravatar").GetBoolean()));
        Assert.Equal((HttpStatusCode.Forbidden, Problems.SwitchedOff), Short(await RequestAsync(scene.Alice, Alice)));
        Assert.Equal((HttpStatusCode.Forbidden, Problems.SwitchedOff), Short(await AskAsync(scene, Alice)));
        Assert.Equal((HttpStatusCode.Forbidden, Problems.SwitchedOff), Short(await scene.Alice.GetAsync("/api/v1/account/gravatar")));
    }

    [Fact]
    public async Task MailServerThatIsAway_HoldsNobodyUp_AndGetsTheMailLater()
    {
        int port;
        await using (FakeMailServer gone = new())
        {
            port = gone.Port;
        }

        await using Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder => FakeMailServer.Configure(builder, port));
        scene.Server.Services.GetRequiredService<Mailer>().Pauses = [.. Enumerable.Repeat(TimeSpan.FromMilliseconds(100), 100)];
        Assert.Equal(HttpStatusCode.Accepted, (await RequestAsync(scene.Alice, Alice)).Status);
        await scene.Server.UntilAsync(() => scene.Server.Services.GetRequiredService<Mailer>().LastFailure is { Failure: MailFailure.NotReachable });
        (_, string status, _) = await scene.Server.CommandAsync("status");
        Assert.Contains("the mail server does not answer", status, StringComparison.Ordinal);

        await using FakeMailServer back = new(port);
        Assert.Equal(HttpStatusCode.NoContent, (await EnterAsync(scene.Alice, await back.CodeAsync(Alice))).Status);

        // What nobody takes is not sent again.
        back.Refusal = "550 unknown";
        await RequestAsync(scene.Bob, Bob);
        await scene.Server.UntilAsync(() => scene.Server.Services.GetRequiredService<Mailer>().LastFailure is { Failure: MailFailure.Refused });
    }

    [Fact]
    public async Task RepeatedSignIn_GivesTheSameDevice_OnlyToTheSameProgram()
    {
        await using Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), arguments: ["--Nexus:Accounts:EnrolmentsPerMinute=100"]);
        string code = await scene.Server.CreateCodeAsync("alice");
        string token = Server.Accounts.Secrets.NewToken();
        Accounts.Answer[] answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => scene.Server.EnrolAsync(code, "Laptop", chosen: token)));
        Assert.All(answers, answer => Assert.Equal((HttpStatusCode.Created, token), (answer.Status, answer.Body.GetProperty("token").GetString())));
        Assert.Single(answers.Select(answer => answer.Body.GetProperty("device").GetProperty("id").GetGuid()).Distinct());
        Assert.Equal(4L, await scene.CountAsync("devices"));

        Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await scene.Server.EnrolAsync(code, "Thief", chosen: Server.Accounts.Secrets.NewToken())));
        Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await scene.Server.EnrolAsync(code, "Thief")));
        string another = await scene.Server.CreateCodeAsync("bob");
        Assert.Equal((HttpStatusCode.BadRequest, Problems.InvalidToken), Short(await scene.Server.EnrolAsync(another, chosen: "short")));
        Assert.Equal((HttpStatusCode.BadRequest, Problems.InvalidToken), Short(await scene.Server.EnrolAsync(another, origin: RunningServer.Origin, chosen: token)));

        // Signed out is signed out.
        await scene.Server.SendAsync(HttpMethod.Delete, "/api/v1/devices/current", token: token);
        Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await scene.Server.EnrolAsync(code, "Laptop", chosen: token)));
    }

    /// <summary>A full queue of mails refuses a new address before anything changes: the one waiting stays.</summary>
    [Fact]
    public async Task FullQueue_KeepsTheAddressThatWaits()
    {
        await using FakeMailServer mail = new();
        await using Scene scene = await SceneAsync(mail);
        Mailer mailer = scene.Server.Services.GetRequiredService<Mailer>();
        Assert.Equal(HttpStatusCode.Accepted, (await RequestAsync(scene.Alice, Alice)).Status);
        string waiting = await mail.CodeAsync(Alice);

        mailer.MaxWaiting = 0;
        Assert.Equal(HttpStatusCode.TooManyRequests, (await RequestAsync(scene.Alice, "a.new@example.test")).Status);
        Assert.Equal((null, Alice), await EmailAsync(scene.Alice));
        Assert.Equal(HttpStatusCode.NoContent, (await EnterAsync(scene.Alice, waiting)).Status);
        Assert.Equal((Alice, null), await EmailAsync(scene.Alice));

        // The next attempt sends one mail.
        mailer.MaxWaiting = 500;
        Assert.Equal(HttpStatusCode.Accepted, (await RequestAsync(scene.Alice, "a.new@example.test")).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await EnterAsync(scene.Alice, await mail.CodeAsync("a.new@example.test"))).Status);
        Assert.Single(mail.Mails, sent => sent.To == "a.new@example.test");
    }

    /// <summary>Signing out everybody withdraws every code, also those that confirm an address.</summary>
    [Fact]
    public async Task RevokeAll_WithdrawsCodesToConfirm()
    {
        await using FakeMailServer mail = new();
        await using Scene scene = await SceneAsync(mail);
        Assert.Equal(HttpStatusCode.Accepted, (await RequestAsync(scene.Alice, Alice)).Status); // Only this one.
        string toConfirm = await mail.CodeAsync(Alice);
        await ConfirmAsync(scene.Bob, mail, Bob);
        Assert.Equal(HttpStatusCode.Accepted, (await RequestAsync(scene.Bob, "bob.new@example.test")).Status); // Both kinds.
        Assert.Equal(HttpStatusCode.Accepted, (await AskAsync(scene, Bob)).Status);
        await mail.CodeAsync(Bob, 2);
        Assert.Equal(3L, await scene.CountAsync("email_codes"));

        Assert.Equal(0, (await DoneAsync(scene, "revoke-all", "--yes")).Item1);
        Assert.Equal(0L, await scene.CountAsync("email_codes"));
        Assert.Equal(0, (await DoneAsync(scene, "revoke-all", "--yes")).Item1);

        Accounts.Answer again = await scene.Server.EnrolAsync(await scene.Server.CreateCodeAsync("alice"));
        Device alice = scene.Alice with { Token = again.Body.GetProperty("token").GetString()! };
        Assert.Equal((HttpStatusCode.BadRequest, Problems.CodeNotValid), Short(await EnterAsync(alice, toConfirm)));
        Assert.Equal((null, null), await EmailAsync(alice));
    }

    [Fact]
    public async Task Administrator_SetsAndRemovesAddresses_AfterThePassword()
    {
        await using FakeMailServer mail = new();
        await using Scene scene = await SceneAsync(mail);
        AdminPage page = await AdminPage.SignInAsync(scene.Server);
        string path = $"users/{scene.Alice.User}";
        AdminPage.Answer changed = await page.SendAsync(HttpMethod.Patch, path, new { email = Alice });
        Assert.Equal((HttpStatusCode.OK, Alice), (changed.Status, changed.Body.GetProperty("email").GetString()));
        Assert.Equal((Alice, null), await EmailAsync(scene.Alice)); // Counts at once.

        Assert.Equal(Problems.EmailTaken, (await page.SendAsync(HttpMethod.Patch, $"users/{scene.Bob.User}", new { email = Alice.ToLowerInvariant() })).Type);
        Assert.Equal(Problems.EmailTaken, (await page.SendAsync(HttpMethod.Post, "users", new { loginName = "dave", email = Alice })).Type);
        Assert.Equal(Problems.LoginNameTaken, (await page.SendAsync(HttpMethod.Post, "users", new { loginName = "bob", email = Bob })).Type);
        Assert.Equal(Problems.InvalidEmail, (await page.SendAsync(HttpMethod.Post, "users", new { loginName = "dave", email = "dave" })).Type);
        Assert.Equal(HttpStatusCode.Created, (await page.SendAsync(HttpMethod.Post, "users", new { loginName = "dave", email = "dave@example.test" })).Status);

        scene.Clock.Forward(TimeSpan.FromMinutes(11));
        Assert.Equal(Problems.ConfirmationRequired, (await page.SendAsync(HttpMethod.Patch, path, new { email = "thief@example.test" })).Type);
        Assert.Equal((Alice, null), await EmailAsync(scene.Alice));
        Assert.Equal((0, string.Empty), await DoneAsync(scene, "user", "edit", "alice", "--name", "Alice", "--email", ""));
        Assert.Equal((null, null), await EmailAsync(scene.Alice));
        Assert.Contains("no longer belongs", await mail.MailAsync(Alice), StringComparison.Ordinal);
        Assert.Contains("ChangeEmail", (await page.GetAsync("audit")).Body.GetRawText(), StringComparison.OrdinalIgnoreCase);

        Assert.Equal(JsonValueKind.Null, (await page.SendAsync(HttpMethod.Post, "mail/test", new { address = "test@example.test" })).Body.GetProperty("failure").ValueKind);
        await mail.MailAsync("test@example.test");
        mail.Refusal = "550 unknown";
        Assert.Equal("refused", (await page.SendAsync(HttpMethod.Post, "mail/test", new { address = "test@example.test" })).Body.GetProperty("failure").GetString());
    }

    private static (HttpStatusCode, string?) Short(Accounts.Answer answer) => (answer.Status, answer.Type);

    private static Task<Accounts.Answer> RequestAsync(Device device, string address) => device.PostAsync("/api/v1/account/email", new { address });

    private static Task<Accounts.Answer> EnterAsync(Device device, string code) => device.PostAsync("/api/v1/account/email/confirmation", new { code });

    private static Task<Accounts.Answer> AskAsync(Scene scene, string address) => scene.Server.SendAsync(HttpMethod.Post, "/api/v1/sign-in/email", new { address });

    private static async Task ConfirmAsync(Device device, FakeMailServer mail, string address, bool waiting = false)
    {
        Assert.Equal(HttpStatusCode.Accepted, (await RequestAsync(device, address)).Status);
        if (waiting)
        {
            Assert.Equal((null, address), await EmailAsync(device));
        }

        Assert.Equal(HttpStatusCode.NoContent, (await EnterAsync(device, await mail.CodeAsync(address))).Status);
    }

    private static async Task<(string? Email, string? Waiting)> EmailAsync(Device device)
    {
        JsonElement account = (await device.GetAsync("/api/v1/account")).Body;
        return (account.GetProperty("email").GetString(), account.GetProperty("emailToConfirm").GetString());
    }

    private static async Task<(int, string)> DoneAsync(Scene scene, params string[] command)
    {
        (int exitCode, _, string error) = await scene.Server.CommandAsync(command);
        return (exitCode, error);
    }

    private async Task<Scene> SceneAsync(FakeMailServer mail) => await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), mail.Configure);
}
