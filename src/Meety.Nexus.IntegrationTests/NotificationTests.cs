using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Notifications;
using Meety.Nexus.Server.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Waking devices that do not listen. Two providers of tests, with different registrations, use
/// the same table, routes and worker as Web Push: a new provider needs no change of either.</summary>
public sealed class NotificationTests(PostgresServer postgres)
{
    private const string Path = "/api/v1/devices/current/notifications";

    [Fact]
    public async Task WithoutProviders_NothingIsOffered_AndCallsRingAsBefore()
    {
        await using Scene scene = await SceneAsync();
        Accounts.Answer list = await scene.Bob.GetAsync(Path);
        Assert.Equal(HttpStatusCode.OK, list.Status);
        Assert.Equal(0, list.Body.GetProperty("providers").GetArrayLength());
        Accounts.Answer refused = await scene.Bob.PutAsync($"{Path}/web-push", new { registration = new { endpoint = "https://fcm.googleapis.com/x" } });
        Assert.Equal((HttpStatusCode.NotFound, Problems.ProviderNotFound), (refused.Status, refused.Type));
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Bob.DeleteAsync($"{Path}/web-push")).Status);
        Assert.Equal(HttpStatusCode.OK, (await scene.Alice.CallAsync(scene.Bob)).Status);
        Assert.Equal("connecting", await scene.Bob.StateAsync());
    }

    [Fact]
    public async Task TwoProviders_ShareTableAndRoutes_AndEachWakesOncePerCall()
    {
        TokenProvider tokens = new();
        BoxProvider boxes = new();
        await using Scene scene = await SceneAsync(tokens, boxes);
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Bob.PutAsync($"{Path}/test-token", new { registration = new { token = "bob-token" } })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Bob.PutAsync($"{Path}/test-box", BoxRegistration(7, "secret-one"))).Status);
        JsonElement providers = (await scene.Bob.GetAsync(Path)).Body.GetProperty("providers");
        Assert.Equal(["test-box:True", "test-token:True"], providers.EnumerateArray().Select(row => $"{row.GetProperty("id").GetString()}:{row.GetProperty("registered").GetBoolean()}"));
        Assert.Equal("v", providers[0].GetProperty("options").GetProperty("k").GetString());
        Assert.Equal(2, await scene.CountAsync("notification_bindings"));
        Assert.Equal(0, await PostgresServer.ReadAsync<long>(scene.Connection, "SELECT count(*) FROM notification_bindings WHERE registration LIKE '%secret%' OR registration LIKE '%bob-token%'"));

        Assert.Equal(HttpStatusCode.OK, (await scene.Alice.CallAsync(scene.Bob)).Status);
        Assert.Equal("bob-token", (await tokens.NextAsync()).Registration);
        Sent box = await boxes.NextAsync();
        Assert.Equal("""{"host":"box.test","box":7,"secret":"secret-one"}""", box.Registration);
        Assert.InRange(box.TimeToLive, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(18));

        await Task.Delay(TimeSpan.FromSeconds(1.5), TestContext.Current.CancellationToken); // Rounds of the worker.
        Assert.Equal((1, 1), (tokens.Sent.Count, boxes.Sent.Count));
    }

    [Fact]
    public async Task Registration_IsReplacedInPlace_AndTheSameAgainChangesNothing()
    {
        BoxProvider boxes = new();
        await using Scene scene = await SceneAsync(boxes);
        await scene.Bob.PutAsync($"{Path}/test-box", BoxRegistration(7, "secret-one"));
        await scene.Bob.PutAsync($"{Path}/test-box", BoxRegistration(7, "secret-one"));
        Assert.Equal(1, await GenerationAsync(scene));
        await scene.Bob.PutAsync($"{Path}/test-box", BoxRegistration(7, "secret-two"));
        await scene.Bob.PutAsync($"{Path}/test-box", BoxRegistration(8, "secret-two"));
        Assert.Equal((1L, 3L), (await scene.CountAsync("notification_bindings"), await GenerationAsync(scene)));
        Accounts.Answer invalid = await scene.Bob.PutAsync($"{Path}/test-box", new { registration = new { token = "x" } });
        Assert.Equal((HttpStatusCode.BadRequest, Problems.InvalidRegistration), (invalid.Status, invalid.Type));
        Assert.Equal(HttpStatusCode.BadRequest, (await scene.Bob.PutAsync($"{Path}/test-box", new { })).Status);
    }

    [Fact]
    public async Task Destination_WakesOneUserOnly_AndMovesBetweenOwnDevices()
    {
        TokenProvider tokens = new();
        await using Scene scene = await SceneAsync(tokens);
        Device phone = await scene.SecondDeviceAsync("bob", scene.Bob);
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Bob.PutAsync($"{Path}/test-token", new { registration = new { token = "shared" } })).Status);
        Accounts.Answer taken = await scene.Carol.PutAsync($"{Path}/test-token", new { registration = new { token = "shared" } });
        Assert.Equal((HttpStatusCode.Conflict, Problems.RegistrationTaken), (taken.Status, taken.Type));
        Assert.Equal(HttpStatusCode.NoContent, (await phone.PutAsync($"{Path}/test-token", new { registration = new { token = "shared" } })).Status);
        Assert.False((await scene.Bob.GetAsync(Path)).Body.GetProperty("providers")[0].GetProperty("registered").GetBoolean());
        Assert.True((await phone.GetAsync(Path)).Body.GetProperty("providers")[0].GetProperty("registered").GetBoolean());

        Assert.Equal(HttpStatusCode.NoContent, (await phone.DeleteAsync("/api/v1/devices/current")).Status);
        Assert.Equal(0, await scene.CountAsync("notification_bindings"));
    }

    [Fact]
    public async Task DeviceThatRings_IsNotWoken()
    {
        TokenProvider tokens = new() { Answer = _ => new Delivery(DeliveryOutcome.Failed) };
        await using Scene scene = await SceneAsync(tokens);
        Device phone = await scene.SecondDeviceAsync("bob", scene.Bob);
        await scene.Bob.PutAsync($"{Path}/test-token", new { registration = new { token = "laptop" } });
        await phone.PutAsync($"{Path}/test-token", new { registration = new { token = "phone" } });
        Guid call = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
        NotificationService notifications = scene.Server.Services.GetRequiredService<NotificationService>();
        Assert.Empty(await notifications.WakesAsync(10, CancellationToken.None)); // A listening device says that it rings first.
        scene.Clock.Forward(NotificationService.Grace);
        Assert.Equal(["laptop", "phone"], (await notifications.WakesAsync(10, CancellationToken.None)).Select(wake => wake.Registration).Order());

        await scene.Bob.ActAsync(call, "ringing");
        Assert.Equal(["phone"], (await notifications.WakesAsync(10, CancellationToken.None)).Select(wake => wake.Registration));
        await scene.Alice.ActAsync(call, "cancel");
        List<Wake> missed = await notifications.WakesAsync(10, CancellationToken.None);
        Assert.Equal(["laptop", "phone"], missed.Select(wake => wake.Registration).Order());
        Assert.All(missed, wake => Assert.True(wake.Missed));
    }

    [Fact]
    public async Task NotifiedDevice_ShowsTheCallerNotified_UntilTheAppRings_AndIsNotWokenAgain()
    {
        await using Scene scene = await SceneAsync(new TokenProvider());
        await scene.Bob.PutAsync($"{Path}/test-token", new { registration = new { token = "bob" } });
        NotificationService notifications = scene.Server.Services.GetRequiredService<NotificationService>();
        Guid call = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();

        Assert.Equal("notified", (await scene.Bob.ActAsync(call, "notified")).Body.GetProperty("call").GetProperty("state").GetString());
        Assert.Equal("notified", (await scene.Alice.GetAsync("/api/v1/calls/current")).Body.GetProperty("current").GetProperty("state").GetString());
        scene.Clock.Forward(TimeSpan.FromSeconds(30)); // Beyond the 20 s of connecting.
        Assert.Empty(await notifications.WakesAsync(10, CancellationToken.None));

        Assert.Equal("ringing", (await scene.Bob.ActAsync(call, "ringing")).Body.GetProperty("call").GetProperty("state").GetString());
        Assert.Equal("ringing", (await scene.Bob.ActAsync(call, "notified")).Body.GetProperty("call").GetProperty("state").GetString());
    }

    [Fact]
    public async Task ReportOfAnotherDevice_GivesMoreTime_ButNoSecondWake()
    {
        TokenProvider tokens = new();
        await using Scene scene = await SceneAsync(tokens);
        Device phone = await scene.SecondDeviceAsync("bob", scene.Bob);
        await scene.Bob.PutAsync($"{Path}/test-token", new { registration = new { token = "laptop" } });
        await phone.PutAsync($"{Path}/test-token", new { registration = new { token = "phone" } });
        Guid call = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
        await tokens.NextAsync();
        await tokens.NextAsync();

        await phone.ActAsync(call, "notified"); // The call now lasts 45 s from here.
        scene.Clock.Forward(TimeSpan.FromSeconds(25)); // Beyond the 20 s of connecting.
        await Task.Delay(TimeSpan.FromSeconds(1.5), TestContext.Current.CancellationToken); // Rounds of the worker.
        Assert.Equal(2, tokens.Sent.Count);
    }

    [Fact]
    public async Task Wakes_ComeInPages_InAFixedOrder()
    {
        await using Scene scene = await SceneAsync(new TokenProvider());
        await scene.Bob.PutAsync($"{Path}/test-token", new { registration = new { token = "bob" } });
        NotificationService notifications = scene.Server.Services.GetRequiredService<NotificationService>();
        for (int i = 0; i < 3; i++)
        {
            Guid missed = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
            await scene.Alice.ActAsync(missed, "cancel");
        }

        List<WakePage> pages = [];
        for (int skip = 0; skip < 3; skip++)
        {
            pages.Add(await notifications.WakesAsync(true, skip, 1, CancellationToken.None));
        }

        Assert.Equal(3, pages.SelectMany(page => page.Wakes).Select(wake => wake.CallId).Distinct().Count());
        Assert.All(pages, page => Assert.True(page.More));
        Assert.False((await notifications.WakesAsync(true, 3, 1, CancellationToken.None)).More);
    }

    [Fact]
    public async Task MissedCall_WakesOnceMore_AndNotForADeclinedOrSeenOne()
    {
        TokenProvider tokens = new();
        await using Scene scene = await SceneAsync(tokens);
        await scene.Bob.PutAsync($"{Path}/test-token", new { registration = new { token = "bob" } });
        NotificationService notifications = scene.Server.Services.GetRequiredService<NotificationService>();

        Guid cancelled = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
        await scene.Alice.ActAsync(cancelled, "cancel"); // Before the grace: no wake while it rang.
        Assert.Equal("bob", (await tokens.NextAsync()).Registration);
        Assert.InRange(tokens.Sent.Single().TimeToLive, TimeSpan.FromMinutes(9), NotificationService.MissedWindow);
        await Task.Delay(TimeSpan.FromSeconds(1.5), TestContext.Current.CancellationToken); // Rounds of the worker.
        Assert.Single(tokens.Sent);

        Guid declined = (await scene.Carol.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
        await scene.Bob.ActAsync(declined, "decline");
        Assert.DoesNotContain(await notifications.WakesAsync(10, CancellationToken.None), wake => wake.CallId == declined);

        long revision = (await scene.Bob.GetAsync("/api/v1/calls")).Body.GetProperty("revision").GetInt64();
        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.PostAsync("/api/v1/calls/seen", new { revision })).Status);
        Assert.Empty(await notifications.WakesAsync(10, CancellationToken.None));
    }

    [Fact]
    public async Task Gone_RemovesTheRegistration_UnlessItWasReplacedSince()
    {
        BoxProvider boxes = new() { Answer = _ => new Delivery(DeliveryOutcome.Gone) };
        await using Scene scene = await SceneAsync(boxes);
        await scene.Bob.PutAsync($"{Path}/test-box", BoxRegistration(7, "secret-one"));
        NotificationService notifications = scene.Server.Services.GetRequiredService<NotificationService>();
        Guid call = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
        await boxes.NextAsync();
        await UntilAsync(async () => await scene.CountAsync("notification_bindings") == 0);

        await scene.Bob.PutAsync($"{Path}/test-box", BoxRegistration(7, "secret-two"));
        Guid binding = await PostgresServer.ReadAsync<Guid>(scene.Connection, "SELECT id FROM notification_bindings");
        await scene.Bob.PutAsync($"{Path}/test-box", BoxRegistration(7, "secret-three"));
        await notifications.ForgetAsync(new Wake(call, DateTimeOffset.MaxValue, binding, "test-box", 1, 1, string.Empty), scene.Server.Services.GetRequiredService<DatabaseOwner>().Current!, CancellationToken.None);
        Assert.Equal(1, await scene.CountAsync("notification_bindings"));
    }

    [Fact]
    public async Task Retry_IsBounded_AndBroken_StopsTheProvider()
    {
        TokenProvider tokens = new() { Answer = _ => new Delivery(DeliveryOutcome.Retry, TimeSpan.Zero) };
        BoxProvider boxes = new() { Answer = _ => new Delivery(DeliveryOutcome.Broken) };
        await using Scene scene = await SceneAsync(tokens, boxes);
        await scene.Bob.PutAsync($"{Path}/test-token", new { registration = new { token = "bob" } });
        await scene.Bob.PutAsync($"{Path}/test-box", BoxRegistration(7, "secret-one"));
        await scene.Alice.CallAsync(scene.Bob);
        for (int i = 0; i < 3; i++)
        {
            await tokens.NextAsync();
        }

        await boxes.NextAsync();
        await Task.Delay(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken); // Longer than a pause between tries.
        Assert.Equal((3, 1), (tokens.Sent.Count, boxes.Sent.Count));
        Assert.Equal(["test-token"], scene.Server.Services.GetRequiredService<NotificationProviders>().Working());
    }

    [Fact]
    public async Task WebPush_SendsAnEmptySignedWake_AndForgetsAGoneEndpoint()
    {
        await using FakePushService push = await FakePushService.StartAsync();
        await using Scene scene = await WebPushSceneAsync(push);
        JsonElement provider = (await scene.Bob.GetAsync(Path)).Body.GetProperty("providers").EnumerateArray().Single();
        Assert.Equal("web-push", provider.GetProperty("id").GetString());
        string publicKey = provider.GetProperty("options").GetProperty("applicationServerKey").GetString()!;
        Assert.Equal(HttpStatusCode.BadRequest, (await scene.Bob.PutAsync($"{Path}/web-push", new { registration = new { endpoint = "ftp://push.test/x" } })).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Bob.PutAsync($"{Path}/web-push", new
        {
            registration = new { endpoint = $"{push.Url}/push/bob", expirationTime = (object?)null, keys = new { p256dh = "BNc", auth = "tB" } },
        })).Status);
        Assert.Equal(0, await PostgresServer.ReadAsync<long>(scene.Connection, "SELECT count(*) FROM notification_bindings WHERE registration LIKE '%push/bob%'"));

        Guid first = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
        Received wake = await push.NextAsync();
        Assert.Equal(("/push/bob", 0, "high"), (wake.Path, wake.Body.Length, wake.Urgency));
        Assert.InRange(int.Parse(wake.TimeToLive, System.Globalization.CultureInfo.InvariantCulture), 1, 20);
        string[] parts = wake.Authorization.Split(", ");
        Assert.StartsWith("vapid t=", parts[0], StringComparison.Ordinal);
        Assert.Equal($"k={publicKey}", parts[1]);
        string[] token = parts[0]["vapid t=".Length..].Split('.');
        using ECDsa check = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = FromBase64Url(publicKey)[1..33], Y = FromBase64Url(publicKey)[33..] },
        });
        Assert.True(check.VerifyData(Encoding.ASCII.GetBytes($"{token[0]}.{token[1]}"), FromBase64Url(token[2]), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        JsonElement claims = JsonDocument.Parse(FromBase64Url(token[1])).RootElement;
        Assert.Equal((push.Url, "mailto:operator@example.test"), (claims.GetProperty("aud").GetString(), claims.GetProperty("sub").GetString()));

        await scene.Alice.ActAsync(first, "cancel");
        Assert.Equal("/push/bob", (await push.NextAsync()).Path); // The missed call.
        push.Status = StatusCodes.Status410Gone;
        await scene.Carol.CallAsync(scene.Bob);
        await push.NextAsync();
        await UntilAsync(async () => await scene.CountAsync("notification_bindings") == 0);
    }

    [Fact]
    public async Task WebPush_ARefusal_ConcernsOnlyThatSubscription()
    {
        await using FakePushService push = await FakePushService.StartAsync();
        await using Scene scene = await WebPushSceneAsync(push);
        push.StatusOf["/push/bob"] = StatusCodes.Status400BadRequest;
        await scene.Bob.PutAsync($"{Path}/web-push", new { registration = new { endpoint = $"{push.Url}/push/bob" } });
        await scene.Carol.PutAsync($"{Path}/web-push", new { registration = new { endpoint = $"{push.Url}/push/carol" } });

        Guid refused = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
        Assert.Equal("/push/bob", (await push.NextAsync()).Path);
        await scene.Alice.ActAsync(refused, "cancel");
        await scene.Alice.CallAsync(scene.Carol);
        await UntilAsync(() => Task.FromResult(push.Wakes.Any(wake => wake.Path == "/push/carol")));
        Assert.Contains("web-push", scene.Server.Services.GetRequiredService<NotificationProviders>().Working());
        Assert.Equal(2, await scene.CountAsync("notification_bindings"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WebPush_WaitsAsLongAsTheServiceAsks(bool asDate)
    {
        await using FakePushService push = await FakePushService.StartAsync();
        await using Scene scene = await WebPushSceneAsync(push);
        await scene.Bob.PutAsync($"{Path}/web-push", new { registration = new { endpoint = $"{push.Url}/push/bob" } });
        push.Status = StatusCodes.Status429TooManyRequests;
        push.RetryAfter = asDate ? (scene.Clock.GetUtcNow() + TimeSpan.FromSeconds(120)).ToString("R") : "120";

        // Cancelled at once: only the missed call is told, with 10 minutes to do so.
        Guid call = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
        await scene.Alice.ActAsync(call, "cancel");
        await push.NextAsync();
        await Task.Delay(TimeSpan.FromSeconds(0.5), TestContext.Current.CancellationToken); // The worker reads the answer.
        scene.Clock.Forward(TimeSpan.FromSeconds(40)); // Beyond the longest own pause of 30 s.
        await Task.Delay(TimeSpan.FromSeconds(1.5), TestContext.Current.CancellationToken);
        Assert.Single(push.Wakes);

        push.Status = StatusCodes.Status201Created;
        scene.Clock.Forward(TimeSpan.FromSeconds(85));
        await push.NextAsync();
        Assert.Equal(2, push.Wakes.Count);
    }

    private async Task<Scene> WebPushSceneAsync(FakePushService push)
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return await Scene.CreateAsync(
            await postgres.CreateDatabaseAsync(),
            builder =>
            {
                RunningServer.WithoutBackgroundWork(builder);
                builder.Services.PostConfigure<WebPushOptions>(options => options.AllowLocal = true);
            },
            ["--Nexus:Notifications:WebPush:Enabled=true", $"--Nexus:Notifications:WebPush:PrivateKey={Convert.ToBase64String(key.ExportPkcs8PrivateKey())}",
                "--Nexus:Notifications:WebPush:Subject=mailto:operator@example.test"]);
    }

    private static object BoxRegistration(int box, string secret) =>
        new { registration = new { address = new { host = "box.test", box }, secret, expires = "2027-01-01T00:00:00Z" } };

    private static Task<long> GenerationAsync(Scene scene) =>
        PostgresServer.ReadAsync<long>(scene.Connection, "SELECT generation FROM notification_bindings");

    private static byte[] FromBase64Url(string text) =>
        Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/') + new string('=', (4 - (text.Length % 4)) % 4));

    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(10));
        while (!await condition())
        {
            await Task.Delay(50, limit.Token);
        }
    }

    private async Task<Scene> SceneAsync(params INotificationProvider[] providers) =>
        await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder =>
        {
            RunningServer.WithoutBackgroundWork(builder);
            foreach (INotificationProvider provider in providers)
            {
                builder.Services.AddSingleton(provider);
            }
        });
}

internal sealed record Sent(string Registration, TimeSpan TimeToLive);

/// <summary>Remembers what it was asked to send.</summary>
internal abstract class TestProvider : INotificationProvider
{
    private int _taken;

    public abstract string Id { get; }

    public int Format => 1;

    public virtual IReadOnlyDictionary<string, string> ClientOptions { get; } = new Dictionary<string, string>();

    public ConcurrentQueue<Sent> Sent { get; } = [];

    public Func<string, Delivery> Answer { get; init; } = _ => Delivery.Accepted;

    public abstract ProviderRegistration? Read(JsonElement registration);

    public Task<Delivery> SendAsync(string registration, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        Sent.Enqueue(new Sent(registration, timeToLive));
        return Task.FromResult(Answer(registration));
    }

    /// <summary>Waits for one more than before.</summary>
    public async Task<Sent> NextAsync()
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(10));
        while (Sent.Count <= _taken)
        {
            await Task.Delay(20, limit.Token);
        }

        return Sent.ElementAt(_taken++);
    }
}

/// <summary>A registration that is one token, which is also where it goes.</summary>
internal sealed class TokenProvider : TestProvider
{
    public override string Id => "test-token";

    public override ProviderRegistration? Read(JsonElement registration) =>
        registration.ValueKind == JsonValueKind.Object && registration.TryGetProperty("token", out JsonElement token)
            && token.GetString() is { Length: > 0 } text
            ? new ProviderRegistration(text, text)
            : null;
}

/// <summary>A structured registration with a secret that changes while the address stays.</summary>
internal sealed class BoxProvider : TestProvider
{
    public override string Id => "test-box";

    public override IReadOnlyDictionary<string, string> ClientOptions { get; } = new Dictionary<string, string> { ["k"] = "v" };

    public override ProviderRegistration? Read(JsonElement registration)
    {
        if (registration.ValueKind != JsonValueKind.Object || !registration.TryGetProperty("address", out JsonElement address)
            || !address.TryGetProperty("host", out JsonElement host) || !address.TryGetProperty("box", out JsonElement box)
            || !registration.TryGetProperty("secret", out JsonElement secret) || box.ValueKind != JsonValueKind.Number)
        {
            return null;
        }

        string stored = JsonSerializer.Serialize(new { host = host.GetString(), box = box.GetInt32(), secret = secret.GetString() });
        return new ProviderRegistration(stored, $"{host.GetString()}/{box.GetInt32()}");
    }
}

internal sealed record Received(string Path, byte[] Body, string Authorization, string TimeToLive, string Urgency);

/// <summary>Takes wakes as a push service of a browser maker would.</summary>
internal sealed class FakePushService : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly SemaphoreSlim _received = new(0);

    private FakePushService(WebApplication app) => _app = app;

    public string Url => _app.Urls.Single();

    public int Status { get; set; } = StatusCodes.Status201Created;

    /// <summary>Overrides <see cref="Status"/> for one path.</summary>
    public ConcurrentDictionary<string, int> StatusOf { get; } = [];

    public string? RetryAfter { get; set; }

    public ConcurrentQueue<Received> Wakes { get; } = [];

    public static async Task<FakePushService> StartAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        WebApplication app = builder.Build();
        FakePushService service = new(app);
        app.MapPost("/push/{id}", async (HttpContext context) =>
        {
            using MemoryStream body = new();
            await context.Request.Body.CopyToAsync(body);
            service.Wakes.Enqueue(new Received(
                context.Request.Path, body.ToArray(), context.Request.Headers.Authorization.ToString(),
                context.Request.Headers["TTL"].ToString(), context.Request.Headers["Urgency"].ToString()));
            service._received.Release();
            context.Response.StatusCode = service.StatusOf.GetValueOrDefault(context.Request.Path.Value!, service.Status);
            if (service.RetryAfter is { } after)
            {
                context.Response.Headers.RetryAfter = after;
            }
        });
        await app.StartAsync(TestContext.Current.CancellationToken);
        return service;
    }

    public async Task<Received> NextAsync()
    {
        Assert.True(await _received.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken), "No wake came.");
        return Wakes.Last();
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _received.Dispose();
    }
}
