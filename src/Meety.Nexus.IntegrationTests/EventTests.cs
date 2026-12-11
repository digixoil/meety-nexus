using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Meety.Nexus.Server.Events;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Meety.Nexus.IntegrationTests;

/// <summary>The event stream, and that every saved change reaches it.</summary>
public sealed class EventTests(PostgresServer postgres)
{
    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Change_ReachesAllStreamsOfBothPeople_AndNobodyElse()
    {
        await using Scene scene = await SceneAsync();
        Device phone = await scene.SecondDeviceAsync("bob", scene.Bob);
        await using Listener alice = await scene.Alice.ListenAsync();
        await using Listener tab1 = await scene.Bob.ListenAsync();
        await using Listener tab2 = await scene.Bob.ListenAsync();
        await using Listener mobile = await phone.ListenAsync();
        await using Listener carol = await scene.Carol.ListenAsync();
        Assert.Equal("text/event-stream", alice.Response.Content.Headers.ContentType?.ToString());
        Assert.True(alice.Response.Headers.CacheControl?.NoStore);

        Accounts.Answer started = await scene.Alice.CallAsync(scene.Bob);
        Assert.Equal($"call {{\"revision\":{await scene.Alice.RevisionAsync()}}}", await alice.NextAsync());
        string expected = $"call {{\"revision\":{await scene.Bob.RevisionAsync()}}}";
        foreach (Listener listener in (Listener[])[tab1, tab2, mobile])
        {
            Assert.Equal(expected, await listener.NextAsync());
        }

        // Carol's stream works, and its first news is her own.
        await scene.Alice.ActAsync(started.Body.GetProperty("call").GetProperty("id").GetGuid(), "cancel");
        await scene.Carol.CallAsync(scene.Alice);
        Assert.Equal($"call {{\"revision\":{await scene.Carol.RevisionAsync()}}}", await carol.NextAsync());
        Assert.Equal(1, await scene.Carol.RevisionAsync());
    }

    [Fact]
    public async Task Deadline_IsAnnouncedToo()
    {
        await using Scene scene = await SceneAsync();
        await using Listener alice = await scene.Alice.ListenAsync();
        await scene.Alice.CallAsync(scene.Bob);
        Assert.Equal("call {\"revision\":1}", await alice.NextAsync());
        scene.Clock.Forward(TimeSpan.FromSeconds(20));
        Assert.Equal("call {\"revision\":2}", await alice.NextAsync()); // by the timer
    }

    [Fact]
    public async Task Nothing_HappensForAWhile_HeartbeatsShowThatTheStreamWorks()
    {
        await using Scene scene = await SceneAsync(new EventTimes { Heartbeat = TimeSpan.FromMilliseconds(100) });
        await using Listener alice = await scene.Alice.ListenAsync();
        for (int beat = 0; beat < 3; beat++)
        {
            Assert.Equal("heartbeat {}", await alice.NextAsync(heartbeats: true));
        }
    }

    [Fact]
    public async Task CallerDisconnectsDuringTheChange_ItIsSavedAndAnnouncedAllTheSame()
    {
        await using Scene scene = await SceneAsync();
        await using Listener bob = await scene.Bob.ListenAsync();
        using CancellationTokenSource request = new();
        ConcurrentQueue<Task> requests = [];
        await scene.Server.Changes.RunAsync([scene.Bob.User], async _ =>
        {
            requests.Enqueue(SendAsync());
            await scene.UntilSomebodyWaitsAsync();
            await request.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Assert.Single(requests));
            await Task.Delay(200, Cancelled); // The server notices that the client has gone.
            return true;
        }, Cancelled);

        Assert.Equal("call {\"revision\":1}", await bob.NextAsync());
        Assert.Equal("connecting", await scene.Bob.StateAsync());

        async Task SendAsync()
        {
            using HttpRequestMessage start = new(HttpMethod.Post, new Uri("/api/v1/calls", UriKind.Relative));
            start.Content = JsonContent.Create(new { requestId = Guid.NewGuid(), userId = scene.Bob.User, type = "audio" });
            start.Headers.Authorization = new AuthenticationHeaderValue("Bearer", scene.Alice.Token);
            using HttpResponseMessage response = await scene.Server.Client.SendAsync(start, request.Token);
        }
    }

    /// <summary>A push service could be added like this, without touching the rules of calls.</summary>
    [Fact]
    public async Task AnotherNotifier_GetsTheSame_AndItsFailureChangesNothing()
    {
        FailingNotifier push = new();
        await using Scene scene = await SceneAsync(configure: builder =>
            builder.Services.Insert(0, ServiceDescriptor.Singleton<INotifier>(push)));
        await using Listener bob = await scene.Bob.ListenAsync();
        Accounts.Answer started = await scene.Alice.CallAsync(scene.Bob);

        Assert.Equal("connecting", started.Body.GetProperty("call").GetProperty("state").GetString());
        Assert.Equal("call {\"revision\":1}", await bob.NextAsync());
        Guid[] both = [.. new[] { scene.Alice.User, scene.Bob.User }.Order()];
        Assert.Equal(both, Assert.Single(push.Changes).Order());
        Assert.Equal(both, Assert.Single(push.Doubts).Order()); // After a failure: look again.
    }

    [Theory]
    [InlineData(Cut.AfterCommit, false)]
    [InlineData(Cut.AfterCommit, true)]
    [InlineData(Cut.BeforeCommit, true)]
    public async Task ConnectionBreaksDuringTheCommit_ClientsAreToldOrHaveToLookAgain(Cut cut, bool unknown)
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using CuttingProxy proxy = new(connection);
        FailingNotifier watching = new() { Fails = false };
        await using RunningServer server = await RunningServer.StartReadyAsync(
            proxy.ConnectionString, configure: builder =>
            {
                RunningServer.WithoutBackgroundWork(builder);
                builder.Services.AddSingleton<INotifier>(watching);
            });
        Guid alice = await ChangesTests.AddUserAsync(server, "alice");
        proxy.AtNextCommit(cut, refuseAfterwards: unknown);

        Task change = server.Changes.RunAsync([alice], async change =>
        {
            await change.RaiseRevisionsAsync(alice);
            return true;
        }, Cancelled);
        if (unknown)
        {
            await Assert.ThrowsAsync<ChangeUncertainException>(() => change);
        }
        else
        {
            await change;
        }

        Assert.Equal((unknown ? 0 : 1, unknown ? 1 : 0), (watching.Changes.Count, watching.Doubts.Count));
    }

    [Fact]
    public async Task Uncertain_ClosesTheStreamsOfTheseUsersOnly()
    {
        await using Scene scene = await SceneAsync();
        await using Listener alice = await scene.Alice.ListenAsync();
        await using Listener bob = await scene.Bob.ListenAsync();
        scene.Server.Services.GetRequiredService<Subscriptions>().Uncertain([scene.Alice.User]);
        Assert.Null(await alice.NextAsync());
        await scene.Bob.CallAsync(scene.Carol);
        Assert.Equal("call {\"revision\":1}", await bob.NextAsync());
    }

    [Fact]
    public async Task ServerStops_StreamsEndAtOnce()
    {
        Scene scene = await SceneAsync();
        await using Listener alice = await scene.Alice.ListenAsync();
        Task stopping = scene.DisposeAsync().AsTask();
        Assert.Null(await alice.NextAsync());
        await stopping.WaitAsync(TimeSpan.FromSeconds(5), Cancelled);
    }

    [Fact]
    public async Task ServerLosesTheDatabase_StreamsEnd_AndBeginAgainAfterwards()
    {
        await using Scene scene = await SceneAsync();
        await using Listener alice = await scene.Alice.ListenAsync();
        Ownership before = scene.Server.Owner.Current!;
        await PostgresServer.ExecuteAsync(scene.Connection, "UPDATE instance SET owner = gen_random_uuid()");
        Assert.Null(await alice.NextAsync());
        await scene.Server.UntilAsync(() => scene.Server.Owner.Current is { } now && now != before);
        await using Listener again = await scene.Alice.ListenAsync();
    }

    [Fact]
    public async Task OneStreamTooMany_IsRefused_AndDoesNotCloseTheOthers()
    {
        await using Scene scene = await SceneAsync();
        Subscriptions subscriptions = scene.Server.Services.GetRequiredService<Subscriptions>();
        Device phone = await scene.SecondDeviceAsync("alice", scene.Alice);
        await using Listener mobile = await phone.ListenAsync(); // Counted separately.
        List<Listener> tabs = [];
        for (int tab = 0; tab < Subscriptions.MaxPerDevice; tab++)
        {
            tabs.Add(await scene.Alice.ListenAsync());
        }

        Accounts.Answer refused = await scene.Alice.GetAsync("/api/v1/events");
        Assert.Equal((HttpStatusCode.TooManyRequests, Problems.TooManyStreams), (refused.Status, refused.Type));
        Assert.Equal(TimeSpan.FromSeconds(10), refused.Headers.RetryAfter?.Delta);
        await scene.Alice.CallAsync(scene.Bob);
        foreach (Listener open in (Listener[])[.. tabs, mobile])
        {
            Assert.Equal("call {\"revision\":2}", await open.NextAsync()); // The phone was the first change.
        }

        // Closing one makes room again.
        await tabs[0].DisposeAsync();
        await scene.Server.UntilAsync(() => subscriptions.Count == Subscriptions.MaxPerDevice);
        tabs[0] = await scene.Alice.ListenAsync();
        foreach (Listener tab in tabs)
        {
            await tab.DisposeAsync();
        }

        await scene.Server.UntilAsync(() => subscriptions.Count == 1);
    }

    /// <summary>Its connection breaks again and again, and the server does not notice any of it.</summary>
    [Fact]
    public async Task ClientThatComesBack_ReplacesItsStream_AndIsNeverLockedOut()
    {
        await using Scene scene = await SceneAsync();
        Subscriptions subscriptions = scene.Server.Services.GetRequiredService<Subscriptions>();
        Device phone = await scene.SecondDeviceAsync("alice", scene.Alice);
        Guid page = Guid.NewGuid();
        await using Listener mobile = await phone.ListenAsync(page); // The same ID by chance.
        await using Listener otherPage = await scene.Alice.ListenAsync(Guid.NewGuid());
        await using Listener withoutId = await scene.Alice.ListenAsync();
        List<Listener> others = [];
        while (others.Count < Subscriptions.MaxPerDevice - 3)
        {
            others.Add(await scene.Alice.ListenAsync(Guid.NewGuid()));
        }

        // Now there is room for one more.
        int all = Subscriptions.MaxPerDevice + 1;
        List<Listener> broken = [];
        for (int attempt = 0; attempt < 2 * Subscriptions.MaxPerDevice; attempt++)
        {
            broken.Add(await scene.Alice.ListenAsync(page));
            Assert.Equal(all, subscriptions.Count);
        }

        await scene.Alice.CallAsync(scene.Bob);
        foreach (Listener open in (Listener[])[broken[^1], otherPage, withoutId, mobile, .. others])
        {
            Assert.Equal("call {\"revision\":2}", await open.NextAsync()); // The phone was the first change.
        }

        foreach (Listener old in broken[..^1])
        {
            Assert.Null(await old.NextAsync());
            await old.DisposeAsync();
        }

        // The end of the old ones has not removed the new one.
        Assert.Equal(all, subscriptions.Count);
        await broken[^1].DisposeAsync();
        await scene.Server.UntilAsync(() => subscriptions.Count == all - 1);
        Assert.Equal(HttpStatusCode.BadRequest, (await scene.Alice.GetAsync("/api/v1/events?stream=x")).Status);
        foreach (Listener open in others)
        {
            await open.DisposeAsync();
        }
    }

    [Fact]
    public async Task DeviceIsRemovedWhileItsStreamOpens_GetsNone()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await RunningServer.StartAsync(connection, map: app => app.Use(async (context, next) =>
        {
            // Here the request is signed in already, and its endpoint has not begun.
            if (context.Request.Path == "/api/v1/events")
            {
                await PostgresServer.ExecuteAsync(connection, "DELETE FROM devices");
            }

            await next(context);
        }));
        await server.UntilAsync(() => server.Owner.Current is not null);
        Accounts.Answer refused = await server.SendAsync(HttpMethod.Get, "/api/v1/events", token: await server.SignInAsync("alice"));
        Assert.Equal((HttpStatusCode.Unauthorized, Problems.SignInRequired), (refused.Status, refused.Type));
        await server.UntilAsync(() => server.Services.GetRequiredService<Subscriptions>().Count == 0);
    }

    private async Task<Scene> SceneAsync(EventTimes? times = null, Action<WebApplicationBuilder>? configure = null) =>
        await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder =>
        {
            builder.Services.AddSingleton(times ?? new EventTimes());
            configure?.Invoke(builder);
        });

    private sealed class FailingNotifier : INotifier
    {
        public bool Fails { get; init; } = true;

        public ConcurrentQueue<Guid[]> Changes { get; } = [];

        public ConcurrentQueue<Guid[]> Doubts { get; } = [];

        public void Changed(IReadOnlyDictionary<Guid, long> revisions)
        {
            Changes.Enqueue([.. revisions.Keys]);
            FailIfAsked();
        }

        public void Uncertain(IReadOnlyCollection<Guid> users)
        {
            Doubts.Enqueue([.. users]);
            FailIfAsked();
        }

        private void FailIfAsked()
        {
            if (Fails)
            {
                throw new InvalidOperationException("The push service is away.");
            }
        }
    }
}
