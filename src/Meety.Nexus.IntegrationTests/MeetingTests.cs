using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Meetings;
using Meety.Nexus.Server.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Meety.Nexus.IntegrationTests;

/// <summary>From the accepted call to the link of the meeting.</summary>
public sealed class MeetingTests(PostgresServer postgres) : IAsyncLifetime
{
    private readonly ConcurrentQueue<string> _logs = [];
    private FakeMeety _meety = null!;

    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _meety = await FakeMeety.StartAsync();

    public ValueTask DisposeAsync() => _meety.DisposeAsync();

    [Fact]
    public async Task AcceptedCall_GetsOneMeeting_AndOnlyTheTwoDevicesGetItsLink()
    {
        await using Scene scene = await SceneAsync();
        Device phone = await scene.SecondDeviceAsync("bob", scene.Bob);
        await using Listener alice = await scene.Alice.ListenAsync();
        Guid id = await AcceptedAsync(scene);
        await alice.UntilRevisionAsync(3); // connecting, provisioning, ready
        await UntilAsync(scene, id, "ready");

        string link = $"{FakeMeety.PublicUrl}/conference/meeting-1";
        foreach (Device device in (Device[])[scene.Alice, scene.Bob, scene.Alice])
        {
            Accounts.Answer joined = await device.ActAsync(id, "join");
            Assert.Equal((HttpStatusCode.OK, link), (joined.Status, joined.Body.GetProperty("url").GetString()));
            Assert.True(joined.Headers.CacheControl?.NoStore);
        }

        Accounts.Answer elsewhere = await phone.ActAsync(id, "join");
        Assert.Equal((HttpStatusCode.Conflict, Problems.OnAnotherDevice), (elsewhere.Status, elsewhere.Type));
        Accounts.Answer stranger = await scene.Carol.ActAsync(id, "join");
        Assert.Equal((HttpStatusCode.NotFound, Problems.CallNotFound), (stranger.Status, stranger.Type));

        // One request with the key. Nobody's camera goes on in an audio call.
        Assert.Equal(
            $$"""POST /integration/v1/meetings Bearer {{FakeMeety.Key}} [{"camera":false,"microphone":true,"joinDirectly":true,"closeOnLeave":true}]""",
            Assert.Single(_meety.Requests));

        string stored = await StoredLinkAsync(scene, id);
        Assert.NotEmpty(stored);
        Assert.DoesNotContain("meeting-1", stored, StringComparison.Ordinal);
        await phone.ActAsync(id, "hang-up");
        Assert.Empty(await StoredLinkAsync(scene, id));
        Accounts.Answer late = await scene.Alice.ActAsync(id, "join");
        Assert.Equal((HttpStatusCode.Conflict, Problems.CallMovedOn), (late.Status, late.Type));
        AssertNothingSecretInLogs("meeting-1");
    }

    [Fact]
    public async Task FirstStart_LogsNeitherWarningsNorErrors()
    {
        await using Scene scene = await SceneAsync();
        // The .NET image in CI sets a port that the test replaces. That warning is not about Nexus.
        Assert.DoesNotContain(_logs, line => (line.StartsWith("Warning", StringComparison.Ordinal) && !line.Contains("HTTP_PORTS", StringComparison.Ordinal))
            || line.StartsWith("Error", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeviceThatIsSignedOutWhileItWaits_GetsNoLink()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await UntilAsync(scene, id, "ready");
        ConcurrentQueue<Task<Accounts.Answer>> waiting = [];
        await scene.Server.Changes.RunAsync([scene.Bob.User], async change =>
        {
            waiting.Enqueue(scene.Bob.ActAsync(id, "join"));
            await scene.UntilSomebodyWaitsAsync();
            change.Database.Devices.RemoveRange(change.Database.Devices.Where(device => device.UserId == scene.Bob.User));
            return true;
        }, Cancelled);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Assert.Single(waiting)).Status);
    }

    [Fact]
    public async Task VideoCall_OpensWithCamera()
    {
        await using Scene scene = await SceneAsync();
        Guid id = (await scene.Alice.CallAsync(scene.Bob, type: "video")).Body.GetProperty("call").GetProperty("id").GetGuid();
        await scene.Bob.ActAsync(id, "accept");
        await UntilAsync(scene, id, "ready");
        Assert.EndsWith("""[{"camera":true,"microphone":true,"joinDirectly":true,"closeOnLeave":true}]""", Assert.Single(_meety.Requests), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Link_OfOneCall_IsOfNoUseInAnother()
    {
        await using Scene scene = await SceneAsync();
        Guid first = await AcceptedAsync(scene);
        await UntilAsync(scene, first, "ready");
        string link = await StoredLinkAsync(scene, first);
        await scene.Alice.ActAsync(first, "hang-up");
        Guid second = await AcceptedAsync(scene);
        await UntilAsync(scene, second, "ready");
        await PostgresServer.ExecuteAsync(scene.Connection, $"UPDATE calls SET meeting_link = '{link}' WHERE id = '{second}'");
        Assert.Equal(HttpStatusCode.Conflict, (await scene.Alice.ActAsync(second, "join")).Status);
    }

    [Fact]
    public async Task AcceptingClientDisconnectsAtOnce_TheMeetingIsCreatedAllTheSame()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await CallAsync(scene);
        await using Listener alice = await scene.Alice.ListenAsync();
        using CancellationTokenSource request = new();
        ConcurrentQueue<Task> requests = [];
        await scene.Server.Changes.RunAsync([scene.Bob.User], async _ =>
        {
            requests.Enqueue(AcceptAsync());
            await scene.UntilSomebodyWaitsAsync();
            await request.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Assert.Single(requests));
            return true;
        }, Cancelled);

        await alice.UntilRevisionAsync(3);
        await UntilAsync(scene, id, "ready");
        Assert.Equal(HttpStatusCode.OK, (await scene.Alice.ActAsync(id, "join")).Status);

        async Task AcceptAsync()
        {
            using HttpRequestMessage accept = new(HttpMethod.Post, new Uri($"/api/v1/calls/{id}/accept", UriKind.Relative));
            accept.Headers.Authorization = new AuthenticationHeaderValue("Bearer", scene.Bob.Token);
            using HttpResponseMessage response = await scene.Server.Client.SendAsync(accept, request.Token);
        }
    }

    [Fact]
    public async Task CallsThatNobodyAccepts_AskForNoMeeting()
    {
        await using Scene scene = await SceneAsync();
        await scene.Bob.ActAsync(await CallAsync(scene), "decline");
        await scene.Alice.ActAsync(await CallAsync(scene), "cancel");
        Guid missed = await CallAsync(scene);
        await scene.Bob.ActAsync(missed, "ringing");
        Assert.Equal("busy", (await scene.Carol.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("state").GetString());
        scene.Clock.Forward(TimeSpan.FromSeconds(45));
        await UntilAsync(scene, missed, "missed");
        Guid unavailable = await CallAsync(scene);
        scene.Clock.Forward(TimeSpan.FromSeconds(20));
        await UntilAsync(scene, unavailable, "unavailable");
        await Task.Delay(1200, Cancelled); // two rounds of the worker
        Assert.Empty(_meety.Requests);
    }

    [Theory]
    [InlineData("https://other.test/conference/abc")]
    [InlineData("https://meet.test.evil.test/conference/abc")]
    [InlineData("https://meet.test@evil.test/conference/abc")]
    [InlineData("https://somebody@meet.test/conference/abc")]
    [InlineData("https://meet.test:8443/conference/abc")]
    [InlineData("http://meet.test/conference/abc")]
    [InlineData("https://meet.test/")]
    [InlineData("/conference/abc")]
    [InlineData(null)]
    public async Task LinkToSomewhereElse_IsNeverHandedOut(string? link)
    {
        _meety.Answer = FakeMeety.Created(link);
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await UntilAsync(scene, id, "failed");
        Accounts.Answer refused = await scene.Alice.ActAsync(id, "join");
        Assert.Equal((HttpStatusCode.Conflict, Problems.CallMovedOn), (refused.Status, refused.Type));
        Assert.Equal("unavailable", refused.Body.GetProperty("call").GetProperty("failure").GetString());
        Assert.Contains(_logs, line => line.StartsWith("Error", StringComparison.Ordinal) && line.Contains("Nexus:Meety:PublicUrl", StringComparison.Ordinal));
        AssertNothingSecretInLogs("conference/abc");
    }

    [Theory]
    [InlineData(503, "urn:meety:capacity-reached", "noFreeMeeting", "Warning")]
    [InlineData(503, "urn:meety:media-unavailable", "unavailable", "Warning")]
    [InlineData(500, null, "unavailable", "Warning")]
    [InlineData(401, "urn:meety:api-key-invalid", "unavailable", "Error")]
    [InlineData(404, null, "unavailable", "Error")]
    [InlineData(429, "urn:meety:rate-limited", "unavailable", "Error")]
    [InlineData(400, "urn:meety:something", "unavailable", "Error")]
    [InlineData(302, null, "unavailable", "Error")]
    public async Task Refusal_FailsTheCall_IsNotRepeated_AndTellsTheOperator(int status, string? type, string failure, string level)
    {
        _meety.Answer = FakeMeety.Problem(status, type, retryAfter: 1);
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await UntilAsync(scene, id, "failed");
        Assert.Equal(failure, (await CallAsync(scene.Bob, id)).GetProperty("failure").GetString());
        Assert.Null(await scene.Alice.StateAsync()); // Nobody is busy any more.
        await Task.Delay(1500, Cancelled);
        Assert.Single(_meety.Requests);
        Assert.Contains(_logs, line => line.StartsWith($"{level} Meety", StringComparison.Ordinal));
        AssertNothingSecretInLogs();
    }

    [Fact]
    public async Task MeetyIsBusy_IsAskedOnceMore()
    {
        int requests = 0;
        _meety.Answer = context => Interlocked.Increment(ref requests) % 3 == 2
            ? _meety.CreateAsync(context)
            : FakeMeety.Problem(503, "urn:meety:server-busy", retryAfter: 1)(context);
        await using Scene scene = await SceneAsync();
        Guid second = await AcceptedAsync(scene);
        await UntilAsync(scene, second, "ready");
        Assert.Equal(2, _meety.Requests.Count);
        await scene.Alice.ActAsync(second, "hang-up");

        // Busy twice: not a third time.
        _meety.Answer = FakeMeety.Problem(503, "urn:meety:server-busy", retryAfter: 1);
        Guid never = await AcceptedAsync(scene);
        await UntilAsync(scene, never, "failed");
        Assert.Equal(4, _meety.Requests.Count);

        // A pause that ends after the deadline is of no use.
        _meety.Answer = FakeMeety.Problem(503, "urn:meety:server-busy", retryAfter: 30);
        Guid late = await AcceptedAsync(scene);
        await UntilAsync(scene, late, "failed");
        Assert.Equal(5, _meety.Requests.Count);
    }

    [Fact]
    public async Task MeetyBreaksTheConnection_FailsTheCall_WithoutAnotherRequest()
    {
        _meety.Answer = context =>
        {
            context.Abort();
            return Task.CompletedTask;
        };
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await UntilAsync(scene, id, "failed");
        await Task.Delay(1200, Cancelled);
        Assert.Single(_meety.Requests);
    }

    /// <summary>With the shortest time that can be set. The request ends with the call, so Meety's silence
    /// keeps nobody else waiting.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MeetyDoesNotFinishItsAnswer_TheCallFailsAtItsDeadline_AndTheNextOneWorks(bool begins)
    {
        TaskCompletionSource givenUp = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _meety.Answer = async context =>
        {
            context.RequestAborted.Register(givenUp.SetResult);
            if (begins)
            {
                context.Response.StatusCode = StatusCodes.Status201Created;
                await context.Response.WriteAsync("{\"key\":\"abc\",", Cancelled);
                await context.Response.Body.FlushAsync(Cancelled);
            }

            await givenUp.Task;
        };
        await using Scene scene = await SceneAsync(provisioningSeconds: 5);
        Guid id = await AcceptedAsync(scene);
        long accepted = Stopwatch.GetTimestamp();
        await UntilAsync(scene, id, "failed");
        Assert.InRange(Stopwatch.GetElapsedTime(accepted).TotalSeconds, 3.5, 7);
        Assert.Equal("unavailable", (await CallAsync(scene.Alice, id)).GetProperty("failure").GetString());
        await givenUp.Task.WaitAsync(TimeSpan.FromSeconds(3), Cancelled);
        _meety.Answer = null;
        await UntilAsync(scene, await AcceptedAsync(scene), "ready");
        Assert.Equal(2, _meety.Requests.Count);
    }

    /// <summary>Slow is not too late.</summary>
    [Fact]
    public async Task MeetyNeedsAWhile_TheCallWaits()
    {
        _meety.Answer = async context =>
        {
            await Task.Delay(3000, Cancelled);
            await _meety.CreateAsync(context);
        };
        await using Scene scene = await SceneAsync(provisioningSeconds: 5);
        Guid id = await AcceptedAsync(scene);
        await Task.Delay(2000, Cancelled);
        Assert.Equal("provisioning", await scene.Alice.StateAsync(id));
        await UntilAsync(scene, id, "ready");
    }

    /// <summary>The clock jumps over the deadline while the answer is on its way, so Nexus still waits for it.</summary>
    [Fact]
    public async Task MeetyAnswersAfterTheDeadline_TheMeetingIsDiscarded()
    {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _meety.Answer = async context =>
        {
            await release.Task;
            await _meety.CreateAsync(context);
        };
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await scene.Server.UntilAsync(() => !_meety.Requests.IsEmpty);
        scene.Clock.Forward(TimeSpan.FromSeconds(30));
        await UntilAsync(scene, id, "failed");
        release.SetResult();
        await UntilAsync(scene, await AcceptedAsync(scene), "ready");
        Assert.Equal("failed", await scene.Bob.StateAsync(id));
        Assert.Empty(await StoredLinkAsync(scene, id));
        Assert.Equal(HttpStatusCode.Conflict, (await scene.Alice.ActAsync(id, "join")).Status);
    }

    [Fact]
    public async Task MeetyIsAway_CallsFailAtOnce_AndWorkAgainWhenItReturns()
    {
        FakeMeety gone = await FakeMeety.StartAsync();
        string address = gone.ApiUrl;
        await using Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder =>
        {
            Configure(builder);
            gone.Configure(builder);
        });
        Guid before = await AcceptedAsync(scene);
        await UntilAsync(scene, before, "ready");
        await scene.Alice.ActAsync(before, "hang-up");
        await gone.DisposeAsync();

        Guid id = await AcceptedAsync(scene);
        long accepted = Stopwatch.GetTimestamp();
        await UntilAsync(scene, id, "failed");
        Assert.True(Stopwatch.GetElapsedTime(accepted) < TimeSpan.FromSeconds(5));
        Assert.Equal("unavailable", (await CallAsync(scene.Bob, id)).GetProperty("failure").GetString());
        Assert.Equal(HttpStatusCode.OK, await scene.Server.StatusAsync("/health/ready"));
        Assert.Contains(_logs, line => line.StartsWith("Warning Meety cannot be reached", StringComparison.Ordinal));

        await using FakeMeety back = await FakeMeety.StartAsync(address);
        await UntilAsync(scene, await AcceptedAsync(scene), "ready");
    }

    /// <summary>Nexus can say nothing about the meeting, which goes on. It only hands out no link any more.</summary>
    [Fact]
    public async Task HangingUp_EndsTheCallForBoth_AndMeetyIsNotAsked()
    {
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await UntilAsync(scene, id, "ready");
        await using Listener alice = await scene.Alice.ListenAsync();
        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.ActAsync(id, "hang-up")).Status);
        Assert.StartsWith("call ", await alice.NextAsync(), StringComparison.Ordinal);
        foreach (Device device in (Device[])[scene.Alice, scene.Bob])
        {
            Assert.Null(await device.StateAsync());
            Assert.Equal("ended", await device.StateAsync(id));
            Accounts.Answer refused = await device.ActAsync(id, "join");
            Assert.Equal((HttpStatusCode.Conflict, Problems.CallMovedOn), (refused.Status, refused.Type));
        }

        Assert.Empty(await StoredLinkAsync(scene, id));
        Assert.Single(_meety.Requests);
        await UntilAsync(scene, await AcceptedAsync(scene), "ready"); // Both can call again at once.
    }

    [Fact]
    public async Task CancelledWhileMeetyCreates_TheMeetingIsDiscarded()
    {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _meety.Answer = async context =>
        {
            await release.Task;
            await _meety.CreateAsync(context);
        };
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await scene.Server.UntilAsync(() => !_meety.Requests.IsEmpty);
        Assert.Equal("provisioning", await scene.Alice.StateAsync());
        string marked = $"SELECT meeting_requested_at IS NOT NULL FROM calls WHERE id = '{id}'";
        Assert.True(await PostgresServer.ReadAsync<bool>(scene.Connection, marked)); // saved before asking
        await scene.Alice.ActAsync(id, "cancel");
        long revision = await scene.Alice.RevisionAsync();
        release.SetResult();

        // The next call gets a meeting, so the late answer was handled before or at the same time.
        Guid next = await AcceptedAsync(scene);
        await UntilAsync(scene, next, "ready");
        Assert.Equal("cancelled", await scene.Bob.StateAsync(id));
        Assert.Empty(await StoredLinkAsync(scene, id));
        Assert.False(await PostgresServer.ReadAsync<bool>(scene.Connection, marked));
        Assert.Equal(revision + 3, await scene.Alice.RevisionAsync());
    }

    [Fact]
    public async Task NexusStopsWhileMeetyCreates_TheCallHasFailedAfterTheStart_AndIsNotContinued()
    {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _meety.Answer = _ => release.Task;
        string connection = await postgres.CreateDatabaseAsync();
        Guid id;
        Device alice;
        await using (Scene scene = await SceneAsync(connection))
        {
            id = await AcceptedAsync(scene);
            alice = scene.Alice;
            await scene.Server.UntilAsync(() => !_meety.Requests.IsEmpty);
        }

        _meety.Answer = null;
        AdjustableClock setBack = new();
        setBack.Forward(TimeSpan.FromSeconds(-10));
        await using RunningServer server = await RunningServer.StartReadyAsync(connection, configure: builder =>
        {
            _meety.Configure(builder);
            builder.Services.AddSingleton<TimeProvider>(setBack);
        });
        Device again = alice with { Server = server };
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
        while (await again.StateAsync(id) != "failed")
        {
            await Task.Delay(20, limit.Token);
        }

        Assert.Single(_meety.Requests);
        release.SetResult();
    }

    [Fact]
    public async Task TwoDevicesAcceptAtTheSameMoment_OneMeetingIsCreated_ForOneOfThem()
    {
        await using Scene scene = await SceneAsync();
        Device phone = await scene.SecondDeviceAsync("bob", scene.Bob);
        Guid id = await CallAsync(scene);
        Accounts.Answer[] both = await Task.WhenAll(scene.Bob.ActAsync(id, "accept"), phone.ActAsync(id, "accept"));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], both.Select(answer => answer.Status).Order());
        await UntilAsync(scene, id, "ready");
        Accounts.Answer[] joined = [await scene.Bob.ActAsync(id, "join"), await phone.ActAsync(id, "join")];
        Assert.Equal(both.Select(answer => answer.Status), joined.Select(answer => answer.Status)); // Whoever accepted.
        await Task.Delay(1200, Cancelled);
        Assert.Single(_meety.Requests);
    }

    /// <summary>Another server could own the database by now, so nothing may go on.</summary>
    [Fact]
    public async Task OwnershipIsLostWhileMeetyCreates_TheRequestIsGivenUp_AndTheCallFails()
    {
        TaskCompletionSource givenUp = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _meety.Answer = context =>
        {
            context.RequestAborted.Register(givenUp.SetResult);
            return givenUp.Task;
        };
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await scene.Server.UntilAsync(() => !_meety.Requests.IsEmpty);
        await RestoreAsync(scene);
        await givenUp.Task.WaitAsync(TimeSpan.FromSeconds(5), Cancelled);
        await UntilAsync(scene, id, "failed");

        // The worker goes on under the new ownership.
        _meety.Answer = null;
        await UntilAsync(scene, await AcceptedAsync(scene), "ready");
        Assert.Equal(2, _meety.Requests.Count);
    }

    [Fact]
    public async Task OwnershipIsLostWhileMeetyIsBusy_ItIsNotAskedAgain()
    {
        _meety.Answer = FakeMeety.Problem(503, "urn:meety:server-busy", retryAfter: 2);
        await using Scene scene = await SceneAsync();
        Guid id = await AcceptedAsync(scene);
        await scene.Server.UntilAsync(() => !_meety.Requests.IsEmpty);
        await RestoreAsync(scene);
        await UntilAsync(scene, id, "failed");
        await Task.Delay(2500, Cancelled);
        Assert.Single(_meety.Requests);
    }

    /// <summary>The server still has a key in its memory that the restored database does not have.</summary>
    [Fact]
    public async Task DatabaseIsRestoredWhileRunning_NewLinksStayReadableAfterTheNextStart()
    {
        string connection = await postgres.CreateDatabaseAsync();
        Guid id;
        Device alice;
        await using (Scene scene = await SceneAsync(connection))
        {
            Guid before = await AcceptedAsync(scene);
            await UntilAsync(scene, before, "ready");
            await scene.Alice.ActAsync(before, "hang-up");
            Assert.Equal(1, await PostgresServer.ExecuteAsync(connection, "DELETE FROM data_protection_keys"));
            await RestoreAsync(scene);
            id = await AcceptedAsync(scene);
            await UntilAsync(scene, id, "ready");
            alice = scene.Alice;
        }

        await using RunningServer server = await RunningServer.StartReadyAsync(connection, configure: Configure);
        Assert.Equal(HttpStatusCode.OK, (await (alice with { Server = server }).ActAsync(id, "join")).Status);
    }

    /// <summary>The framework creates keys on its own, but only the owner may write.</summary>
    [Fact]
    public async Task ServerThatIsNotTheOwner_WritesNoKey()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await RunningServer.StartReadyAsync(
            connection, RunningServer.ShortTimes with { Check = TimeSpan.FromHours(1) }, RunningServer.WithoutBackgroundWork);
        await PostgresServer.ExecuteAsync(connection, "UPDATE instance SET owner = gen_random_uuid()"); // It has not noticed.
        MeetingLinks links = server.Services.GetRequiredService<MeetingLinks>();
        Assert.ThrowsAny<Exception>(() => links.Protect(Guid.NewGuid(), FakeMeety.PublicUrl));
        Assert.Equal(0, await PostgresServer.ReadAsync<long>(connection, "SELECT count(*) FROM data_protection_keys"));
    }

    [Fact]
    public async Task KeyIsGone_TheCallEnds_TheOperatorIsTold_AndEverybodyStaysSignedIn()
    {
        string connection = await postgres.CreateDatabaseAsync();
        Guid id;
        Device alice;
        await using (Scene scene = await SceneAsync(connection))
        {
            id = await AcceptedAsync(scene);
            await UntilAsync(scene, id, "ready");
            alice = scene.Alice;
        }

        // A restart alone does no harm, because the key is in the database.
        await using (RunningServer server = await RunningServer.StartReadyAsync(connection, configure: Configure))
        {
            Assert.Equal(HttpStatusCode.OK, (await (alice with { Server = server }).ActAsync(id, "join")).Status);
        }

        Assert.Equal(1, await PostgresServer.ExecuteAsync(connection, "DELETE FROM data_protection_keys"));
        await using RunningServer without = await RunningServer.StartReadyAsync(connection, configure: Configure);
        alice = alice with { Server = without };
        Accounts.Answer refused = await alice.ActAsync(id, "join");
        Assert.Equal((HttpStatusCode.Conflict, "ended"), (refused.Status, refused.Body.GetProperty("call").GetProperty("state").GetString()));
        Assert.Null(await alice.StateAsync());
        Assert.Contains(_logs, line => line.StartsWith("Error", StringComparison.Ordinal) && line.Contains("cannot be decrypted", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ManyCalls_AreFourRequestsAtATime()
    {
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _meety.Answer = async context =>
        {
            await release.Task;
            await _meety.CreateAsync(context);
        };
        await using Scene scene = await SceneAsync();
        List<(Device Caller, Guid Call)> calls = [];
        for (int pair = 0; pair < 6; pair++)
        {
            Device caller = await scene.SignInAsync($"caller{pair}");
            Device recipient = await scene.SignInAsync($"recipient{pair}");
            Guid id = (await caller.CallAsync(recipient)).Body.GetProperty("call").GetProperty("id").GetGuid();
            await recipient.ActAsync(id, "accept");
            calls.Add((caller, id));
        }

        await scene.Server.UntilAsync(() => _meety.Requests.Count == 4);
        await Task.Delay(1200, Cancelled);
        Assert.Equal(4, _meety.Requests.Count);
        release.SetResult();
        foreach ((Device caller, Guid id) in calls)
        {
            await UntilAsync(scene, id, "ready", caller);
        }

        Assert.Equal((6, 4), (_meety.Requests.Count, _meety.MostAtOnce));
    }

    /// <summary>As if the operator restored a backup while the server runs. It then takes over anew.</summary>
    private static async Task RestoreAsync(Scene scene)
    {
        Ownership before = scene.Server.Owner.Current!;
        await PostgresServer.ExecuteAsync(scene.Connection, "UPDATE instance SET owner = gen_random_uuid()");
        await scene.Server.UntilAsync(() => scene.Server.Owner.Current is { } now && now != before);
    }

    private static async Task<Guid> CallAsync(Scene scene) =>
        (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();

    private static async Task<JsonElement> CallAsync(Device device, Guid id) => (await device.GetAsync($"/api/v1/calls/{id}")).Body.GetProperty("call");

    private static async Task<Guid> AcceptedAsync(Scene scene)
    {
        Guid id = await CallAsync(scene);
        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.ActAsync(id, "accept")).Status);
        return id;
    }

    private static async Task UntilAsync(Scene scene, Guid id, string state, Device? device = null)
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
        string? now;
        while ((now = await (device ?? scene.Alice).StateAsync(id)) != state)
        {
            Assert.False(limit.IsCancellationRequested, $"Still {now} instead of {state}.");
            await Task.Delay(20, Cancelled);
        }
    }

    private static Task<string> StoredLinkAsync(Scene scene, Guid id) =>
        PostgresServer.ReadAsync<string>(scene.Connection, $"SELECT coalesce(meeting_link, '') FROM calls WHERE id = '{id}'");

    private void AssertNothingSecretInLogs(string? link = null)
    {
        Assert.NotEmpty(_logs);
        Assert.DoesNotContain(_logs, line => line.Contains(FakeMeety.Key, StringComparison.Ordinal) || (link is not null && line.Contains(link, StringComparison.Ordinal)));
    }

    private async Task<Scene> SceneAsync(string? connection = null, int provisioningSeconds = 30) =>
        await Scene.CreateAsync(connection ?? await postgres.CreateDatabaseAsync(), builder =>
        {
            Configure(builder);
            builder.Configuration.AddInMemoryCollection([new("Nexus:Calls:ProvisioningSeconds", $"{provisioningSeconds}")]);
        });

    private void Configure(WebApplicationBuilder builder)
    {
        _meety.Configure(builder);
        builder.Configuration.AddInMemoryCollection([new("Nexus:Accounts:EnrolmentsPerMinute", "100")]);
        builder.Logging.AddProvider(new LogCollector(_logs));
    }
}
