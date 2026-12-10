using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Hosting;
using Meety.Nexus.Server.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Calls through the API, with a real database and a clock that the tests set forward.</summary>
public sealed class CallTests(PostgresServer postgres)
{
    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Call_RingsIsAcceptedAndHungUp_AndBothSeeTheSame()
    {
        await using Scene scene = await SceneAsync();
        Accounts.Answer started = await scene.Alice.CallAsync(scene.Bob, "video");
        AssertCall(started, "connecting", version: 1);
        JsonElement call = started.Body.GetProperty("call");
        Assert.Equal(("video", "caller", "Bob Berg", true), (
            call.GetProperty("type").GetString(), call.GetProperty("role").GetString(),
            call.GetProperty("otherUser").GetProperty("displayName").GetString(), call.GetProperty("onThisDevice").GetBoolean()));
        Assert.InRange(call.GetProperty("secondsLeft").GetInt32(), 15, 20);

        Guid id = Id(started);
        JsonElement seen = (await scene.Bob.SituationAsync()).GetProperty("current");
        Assert.Equal((id, "recipient", "Alice Ahl", false), (
            seen.GetProperty("id").GetGuid(), seen.GetProperty("role").GetString(),
            seen.GetProperty("otherUser").GetProperty("displayName").GetString(), seen.GetProperty("onThisDevice").GetBoolean()));

        AssertCall(await scene.Bob.ActAsync(id, "ringing"), "ringing", version: 2);
        AssertCall(await scene.Bob.ActAsync(id, "accept"), "provisioning", version: 3);
        Assert.Equal("provisioning", await scene.Alice.StateAsync());
        await scene.MakeReadyAsync(id);
        AssertCall(await scene.Alice.ActAsync(id, "hang-up"), "ended", version: 5);
        AssertCall(await scene.Bob.ActAsync(id, "hang-up"), "ended", version: 5);
        Assert.Null(await scene.Alice.StateAsync());
        Assert.Null(await scene.Bob.StateAsync());
        Assert.Equal((0L, 0L), (await scene.CountAsync("active_calls"), await scene.CountAsync("ringing_reports")));
    }

    [Fact]
    public async Task Revision_GrowsForBothWithEveryChange_AndWithNothingElse()
    {
        await using Scene scene = await SceneAsync();
        (long alice, long bob) = (await scene.Alice.RevisionAsync(), await scene.Bob.RevisionAsync());
        Guid id = Id(await scene.Alice.CallAsync(scene.Bob));
        await AssertGrownAsync(1);
        await scene.Bob.ActAsync(id, "ringing");
        await AssertGrownAsync(2);
        await scene.Bob.ActAsync(id, "ringing"); // a repetition
        await scene.Alice.ActAsync(id, "accept"); // refused
        await AssertGrownAsync(2);
        await scene.Alice.ActAsync(id, "cancel");
        await AssertGrownAsync(3);

        async Task AssertGrownAsync(int by) =>
            Assert.Equal((alice + by, bob + by), (await scene.Alice.RevisionAsync(), await scene.Bob.RevisionAsync()));
    }

    [Fact]
    public async Task NobodyReports_IsUnavailable_AndRingingWithoutAnAnswer_IsMissed()
    {
        await using Scene scene = await SceneAsync();
        Guid unreported = Id(await scene.Alice.CallAsync(scene.Bob));
        scene.Clock.Forward(TimeSpan.FromSeconds(21));
        Assert.Null(await scene.Alice.StateAsync());
        Assert.Equal("unavailable", await scene.Alice.StateAsync(unreported));

        Guid unanswered = Id(await scene.Alice.CallAsync(scene.Bob));
        await scene.Bob.ActAsync(unanswered, "ringing");
        Device phone = await scene.SecondDeviceAsync("bob", scene.Bob);
        scene.Clock.Forward(TimeSpan.FromSeconds(30));
        AssertCall(await phone.ActAsync(unanswered, "ringing"), "ringing", version: 2);
        scene.Clock.Forward(TimeSpan.FromSeconds(16)); // 46 after the first report, 16 after the second
        Assert.Equal("missed", await scene.Bob.StateAsync(unanswered));
    }

    [Fact]
    public async Task ActionAfterTheDeadline_Loses_AlthoughNobodyHasEndedTheCallYet()
    {
        await using Scene scene = await SceneAsync();
        Guid id = Id(await scene.Alice.CallAsync(scene.Bob));
        scene.Clock.Forward(TimeSpan.FromSeconds(20));
        Assert.Equal("connecting", await scene.StoredStateAsync(id));
        AssertRefused(await scene.Bob.ActAsync(id, "accept"), Problems.CallMovedOn, "unavailable");
        Assert.Equal("unavailable", await scene.StoredStateAsync(id)); // The refusal has ended it.

        // Nobody is busy because of a call whose time is over.
        Guid next = Id(await scene.Alice.CallAsync(scene.Bob));
        scene.Clock.Forward(TimeSpan.FromSeconds(20));
        AssertCall(await scene.Carol.CallAsync(scene.Bob), "connecting", version: 1);
        Assert.Equal("unavailable", await scene.StoredStateAsync(next));
    }

    [Fact]
    public async Task Repetition_AfterTheDeadline_DoesNotShowACallThatIsOver()
    {
        await using Scene scene = await SceneAsync();
        Guid earlier = Id(await scene.Alice.CallAsync(scene.Bob));
        await scene.Alice.ActAsync(earlier, "cancel");
        Guid request = Guid.NewGuid();
        await scene.Alice.CallAsync(scene.Bob, request: request);
        scene.Clock.Forward(TimeSpan.FromSeconds(20));
        AssertNoCurrent(await scene.Alice.ActAsync(earlier, "cancel"));

        await scene.Alice.CallAsync(scene.Bob, request: request = Guid.NewGuid());
        scene.Clock.Forward(TimeSpan.FromSeconds(20));
        Accounts.Answer repeated = await scene.Alice.CallAsync(scene.Bob, request: request);
        AssertCall(repeated, "unavailable", version: 2);
        AssertNoCurrent(repeated);

        static void AssertNoCurrent(Accounts.Answer answer) => Assert.Equal(JsonValueKind.Null, answer.Body.GetProperty("current").ValueKind);
    }

    [Fact]
    public async Task ActionThatWaitsPastTheDeadline_Loses()
    {
        await using Scene scene = await SceneAsync();
        Guid id = Id(await scene.Alice.CallAsync(scene.Bob));
        TaskCompletionSource locked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task other = scene.Server.Changes.RunAsync([scene.Bob.User], async _ =>
        {
            locked.TrySetResult();
            await release.Task;
            return true;
        }, Cancelled);
        await locked.Task.WaitAsync(Cancelled);

        Task<Accounts.Answer> accept = scene.Bob.ActAsync(id, "accept");
        await scene.UntilSomebodyWaitsAsync();
        scene.Clock.Forward(TimeSpan.FromSeconds(20));
        release.SetResult();
        await other;
        AssertRefused(await accept, Problems.CallMovedOn, "unavailable");
    }

    [Fact]
    public async Task Timer_EndsCallsThatNobodyAsksAbout_AlsoAfterARestart()
    {
        string connection = await postgres.CreateDatabaseAsync();
        Guid id;
        await using (Scene scene = await SceneAsync(connection))
        {
            id = Id(await scene.Alice.CallAsync(scene.Bob));
        }

        AdjustableClock clock = new();
        clock.Forward(TimeSpan.FromSeconds(21));
        await using RunningServer server = await RunningServer.StartReadyAsync(
            connection, configure: builder => builder.Services.AddSingleton<TimeProvider>(clock));
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
        while (await PostgresServer.ReadAsync<string>(connection, $"SELECT state FROM calls WHERE id = '{id}'") != "unavailable")
        {
            await Task.Delay(50, limit.Token);
        }

        Assert.True(await PostgresServer.ReadAsync<bool>(connection, $"SELECT ended_at = created_at + interval '20 seconds' FROM calls WHERE id = '{id}'"));
    }

    [Fact]
    public async Task Accept_WithoutAReport_Counts_AndOnlyForOneDevice()
    {
        await using Scene scene = await SceneAsync();
        Device phone = await scene.SecondDeviceAsync("bob", scene.Bob);
        Guid id = Id(await scene.Alice.CallAsync(scene.Bob));
        AssertCall(await scene.Bob.ActAsync(id, "accept"), "provisioning", version: 2);
        AssertCall(await scene.Bob.ActAsync(id, "accept"), "provisioning", version: 2);
        AssertRefused(await phone.ActAsync(id, "accept"), Problems.CallMovedOn, "provisioning");
        Assert.True((await scene.Bob.SituationAsync()).GetProperty("current").GetProperty("onThisDevice").GetBoolean());
        Assert.False((await phone.SituationAsync()).GetProperty("current").GetProperty("onThisDevice").GetBoolean());
        AssertCall(await phone.ActAsync(id, "hang-up"), "cancelled", version: 3);
    }

    [Fact]
    public async Task RequestId_StartsOneCall_UntilTenMinutesAfterItsEnd()
    {
        await using Scene scene = await SceneAsync();
        Guid request = Guid.NewGuid();
        Accounts.Answer[] together = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => scene.Alice.CallAsync(scene.Bob, request: request)));
        Guid id = Id(together[0]);
        Assert.All(together, answer => Assert.Equal((HttpStatusCode.OK, id), (answer.Status, Id(answer))));
        AssertRefused(await scene.Alice.CallAsync(scene.Bob, "video", request), Problems.RequestIdReused);
        AssertRefused(await scene.Alice.CallAsync(scene.Carol, request: request), Problems.RequestIdReused);

        // Another device can choose the same ID.
        AssertCall(await scene.Carol.CallAsync(scene.Bob, request: request), "busy", version: 1);

        await scene.Alice.ActAsync(id, "cancel");
        scene.Clock.Forward(TimeSpan.FromMinutes(9));
        AssertCall(await scene.Alice.CallAsync(scene.Bob, request: request), "cancelled", version: 2);
        scene.Clock.Forward(TimeSpan.FromMinutes(1));
        Accounts.Answer anew = await scene.Alice.CallAsync(scene.Bob, request: request);
        AssertCall(anew, "connecting", version: 1);
        Assert.NotEqual(id, Id(anew));
    }

    [Fact]
    public async Task Busy_ForWhoeverIsInACall_AndTheirCallGoesOn()
    {
        await using Scene scene = await SceneAsync();
        Guid id = Id(await scene.Alice.CallAsync(scene.Bob));
        foreach (Device inACall in (Device[])[scene.Alice, scene.Bob])
        {
            Accounts.Answer busy = await scene.Carol.CallAsync(inACall);
            AssertCall(busy, "busy", version: 1);
            Assert.Equal(JsonValueKind.Null, busy.Body.GetProperty("current").ValueKind);
        }

        AssertRefused(await scene.Alice.CallAsync(scene.Carol), Problems.InACall);
        AssertRefused(await scene.Bob.CallAsync(scene.Carol), Problems.InACall);
        Assert.Equal(("connecting", "connecting"), (await scene.Alice.StateAsync(id), await scene.Bob.StateAsync()));
    }

    [Fact]
    public async Task TwoWhoCallEachOther_MeetInOneCall_IfTheyWantTheSame()
    {
        await using Scene scene = await SceneAsync();
        Guid id = Id(await scene.Alice.CallAsync(scene.Bob));
        AssertRefused(await scene.Bob.CallAsync(scene.Alice, "video"), Problems.InACall);

        Guid request = Guid.NewGuid();
        Accounts.Answer crossing = await scene.Bob.CallAsync(scene.Alice, request: request);
        AssertCall(crossing, "provisioning", version: 2);
        Assert.Equal((id, true), (Id(crossing), crossing.Body.GetProperty("call").GetProperty("onThisDevice").GetBoolean()));
        Assert.Equal(id, Id(await scene.Bob.CallAsync(scene.Alice, request: request)));
        Assert.Equal(1L, await scene.CountAsync("calls"));
    }

    [Fact]
    public async Task TwoWhoCallEachOtherAtTheSameMoment_MeetInOneCall()
    {
        await using Scene scene = await SceneAsync();
        for (int round = 0; round < 5; round++)
        {
            Accounts.Answer[] both = await Task.WhenAll(scene.Alice.CallAsync(scene.Bob), scene.Bob.CallAsync(scene.Alice));
            Assert.All(both, answer => Assert.Equal(HttpStatusCode.OK, answer.Status));
            Assert.Equal(Id(both[0]), Id(both[1]));
            Assert.Equal("provisioning", await scene.Alice.StateAsync());
            await scene.Alice.ActAsync(Id(both[0]), "hang-up");
        }
    }

    [Fact]
    public async Task ForgottenCall_IsEndedByTheNextOne_OnlyIfItIsNamedAndReady()
    {
        await using Scene scene = await SceneAsync();
        Guid forgotten = Id(await scene.Alice.CallAsync(scene.Bob));
        AssertRefused(await scene.Alice.CallAsync(scene.Carol, endCall: forgotten), Problems.InACall); // still rings
        await scene.Bob.ActAsync(forgotten, "accept");
        await scene.MakeReadyAsync(forgotten);
        AssertRefused(await scene.Alice.CallAsync(scene.Carol), Problems.InACall);
        AssertRefused(await scene.Alice.CallAsync(scene.Carol, endCall: Guid.NewGuid()), Problems.InACall);
        Assert.Equal("ready", await scene.Alice.StateAsync(forgotten));

        Guid request = Guid.NewGuid();
        Accounts.Answer next = await scene.Alice.CallAsync(scene.Carol, request: request, endCall: forgotten);
        AssertCall(next, "connecting", version: 1);
        Assert.Equal("ended", await scene.Bob.StateAsync(forgotten));
        Assert.Null(await scene.Bob.StateAsync());
        Assert.Equal(Id(next), Id(await scene.Alice.CallAsync(scene.Carol, request: request, endCall: forgotten)));
    }

    [Fact]
    public async Task CallOfOthers_LooksLikeNone()
    {
        await using Scene scene = await SceneAsync();
        Guid id = Id(await scene.Alice.CallAsync(scene.Bob));
        HashSet<string> answers = [];
        foreach (Guid asked in (Guid[])[id, Guid.NewGuid()])
        {
            answers.Add(Text(await scene.Carol.GetAsync($"/api/v1/calls/{asked}")));
            foreach (string action in (string[])["ringing", "accept", "decline", "cancel", "hang-up"])
            {
                answers.Add(Text(await scene.Carol.ActAsync(asked, action)));
            }
        }

        Assert.Equal($"NotFound {Problems.CallNotFound}", Assert.Single(answers));
        Assert.Equal(("connecting", 2L), (await scene.Alice.StateAsync(), await scene.CountAsync("active_calls")));

        static string Text(Accounts.Answer answer) => $"{answer.Status} {answer.Type}";
    }

    [Fact]
    public async Task Start_WithoutAReachableUserOrWithMissingValues_IsRefused()
    {
        await using Scene scene = await SceneAsync();
        Device gone = new(scene.Server, scene.Bob.Token, Guid.NewGuid());
        await PostgresServer.ExecuteAsync(scene.Connection, "UPDATE users SET disabled = true WHERE login_key = 'carol'");
        foreach (Device nobody in (Device[])[gone, scene.Carol, scene.Alice])
        {
            Accounts.Answer refused = await scene.Alice.CallAsync(nobody);
            Assert.Equal((HttpStatusCode.NotFound, Problems.UserNotFound), (refused.Status, refused.Type));
        }

        Guid request = Guid.NewGuid();
        foreach (object incomplete in (object[])[new { }, new { requestId = request, userId = scene.Bob.User }, new { userId = scene.Bob.User, type = "audio" }, new { requestId = request, type = "audio" }])
        {
            Accounts.Answer refused = await scene.Alice.PostAsync("/api/v1/calls", incomplete);
            Assert.Equal((HttpStatusCode.BadRequest, Problems.InvalidCall), (refused.Status, refused.Type));
        }

        foreach (object type in (object[])["fax", 1])
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await scene.Alice.PostAsync("/api/v1/calls", new { requestId = request, userId = scene.Bob.User, type })).Status);
        }

        Assert.Equal(0L, await scene.CountAsync("calls"));
    }

    [Theory]
    [InlineData("DELETE FROM devices WHERE user_id = '{0}'")]
    [InlineData("UPDATE users SET disabled = true WHERE id = '{0}'")]
    public async Task DeviceThatIsSignedOutAfterTheRequestBegan_ChangesNothing(string signOut)
    {
        await using Scene scene = await SceneAsync();
        Guid id = Id(await scene.Alice.CallAsync(scene.Bob));
        JsonElement me = (await scene.Bob.GetAsync("/api/v1/me")).Body;
        SignedInDevice device = new(me.GetProperty("device").GetProperty("id").GetGuid(), "Test device", new Person(scene.Bob.User, "bob", "Bob Berg"));
        await PostgresServer.ExecuteAsync(scene.Connection, signOut.Replace("{0}", scene.Bob.User.ToString(), StringComparison.Ordinal));

        CallService calls = scene.Server.Services.GetRequiredService<CallService>();
        await Assert.ThrowsAsync<SignedOutException>(() => calls.ActAsync(device, id, CallAction.Accept, Cancelled));
        await Assert.ThrowsAsync<SignedOutException>(() =>
            calls.StartAsync(device, new StartOrder(Guid.NewGuid(), scene.Carol.User, CallType.Audio, null), Cancelled));
        Assert.Equal(HttpStatusCode.Unauthorized, (await scene.Bob.ActAsync(id, "accept")).Status);
        Assert.Equal(("connecting", 1L), (await scene.StoredStateAsync(id), await scene.CountAsync("calls")));
    }

    [Fact]
    public async Task DeviceThatIsSignedOutWhileItWaits_Gets401()
    {
        await using Scene scene = await SceneAsync();
        Guid id = Id(await scene.Alice.CallAsync(scene.Bob));
        ConcurrentQueue<Task<Accounts.Answer>> waiting = [];
        await scene.Server.Changes.RunAsync([scene.Bob.User], async change =>
        {
            waiting.Enqueue(scene.Bob.ActAsync(id, "accept"));
            await scene.UntilSomebodyWaitsAsync();
            change.Database.Devices.RemoveRange(change.Database.Devices.Where(device => device.UserId == scene.Bob.User));
            return true;
        }, Cancelled);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Assert.Single(waiting)).Status);
        Assert.Equal("connecting", await scene.StoredStateAsync(id));
    }

    [Fact]
    public async Task Starting_TooOften_IsRefused_ForThisUserOnly()
    {
        await using Scene scene = await SceneAsync(startsPerMinute: 2);
        for (int start = 0; start < 2; start++)
        {
            await scene.Alice.ActAsync(Id(await scene.Alice.CallAsync(scene.Bob)), "cancel");
        }

        Accounts.Answer refused = await scene.Alice.CallAsync(scene.Bob);
        Assert.Equal((HttpStatusCode.TooManyRequests, Problems.TooManyRequests), (refused.Status, refused.Type));
        AssertCall(await scene.Carol.CallAsync(scene.Bob), "connecting", version: 1);
    }

    private static Guid Id(Accounts.Answer answer) => answer.Body.GetProperty("call").GetProperty("id").GetGuid();

    private static void AssertCall(Accounts.Answer answer, string state, int version)
    {
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        JsonElement call = answer.Body.GetProperty("call");
        Assert.Equal((state, version), (call.GetProperty("state").GetString(), call.GetProperty("version").GetInt32()));
    }

    /// <summary>A refusal also says what is true now.</summary>
    private static void AssertRefused(Accounts.Answer answer, string type, string? state = null)
    {
        Assert.Equal((HttpStatusCode.Conflict, type), (answer.Status, answer.Type));
        Assert.True(answer.Body.GetProperty("revision").GetInt64() > 0);
        Assert.True(answer.Body.TryGetProperty("current", out _));
        Assert.Equal(state, answer.Body.GetProperty("call") is { ValueKind: JsonValueKind.Object } call ? call.GetProperty("state").GetString() : null);
    }

    /// <summary>Without the timer, so that each test shows that nothing depends on it.</summary>
    private async Task<Scene> SceneAsync(string? connection = null, int startsPerMinute = 1000)
    {
        connection ??= await postgres.CreateDatabaseAsync();
        AdjustableClock clock = new();
        RunningServer server = await RunningServer.StartReadyAsync(connection, configure: builder =>
        {
            builder.Services.AddSingleton<TimeProvider>(clock);
            builder.Services.Remove(builder.Services.Single(service => service.ServiceType == typeof(IHostedService) && service.ImplementationType == typeof(DeadlineTimer)));
            builder.Configuration.AddInMemoryCollection([new("Nexus:Calls:StartsPerMinute", $"{startsPerMinute}")]);
        });
        return new Scene(connection, server, clock, await SignInAsync("alice", "Alice Ahl"), await SignInAsync("bob", "Bob Berg"), await SignInAsync("carol", "Carol Dahl"));

        async Task<Device> SignInAsync(string login, string name)
        {
            string token = await server.SignInAsync(login, name);
            return new Device(server, token, (await server.SendAsync(HttpMethod.Get, "/api/v1/me", token: token)).Body.GetProperty("user").GetProperty("id").GetGuid());
        }
    }

    private sealed record Scene(string Connection, RunningServer Server, AdjustableClock Clock, Device Alice, Device Bob, Device Carol) : IAsyncDisposable
    {
        public async Task<Device> SecondDeviceAsync(string login, Device first) =>
            new(Server, (await Server.EnrolAsync(await Server.CreateCodeAsync(login), "Phone")).Body.GetProperty("token").GetString()!, first.User);

        public Task<string> StoredStateAsync(Guid call) => PostgresServer.ReadAsync<string>(Connection, $"SELECT state FROM calls WHERE id = '{call}'");

        public Task<long> CountAsync(string table) => PostgresServer.ReadAsync<long>(Connection, $"SELECT count(*) FROM {table}");

        /// <summary>What the creation of the meeting will do.</summary>
        public async Task MakeReadyAsync(Guid call) => Assert.Equal(1, await PostgresServer.ExecuteAsync(
            Connection, $"UPDATE calls SET state = 'ready', version = version + 1, deadline = deadline + interval '2 hours' WHERE id = '{call}' AND state = 'provisioning'"));

        public async Task UntilSomebodyWaitsAsync()
        {
            using CancellationTokenSource limit = new(TimeSpan.FromSeconds(20));
            while (await PostgresServer.ReadAsync<long>(
                Connection, "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") == 0)
            {
                await Task.Delay(20, limit.Token);
            }
        }

        public ValueTask DisposeAsync() => Server.DisposeAsync();
    }

    private sealed record Device(RunningServer Server, string Token, Guid User)
    {
        public Task<Accounts.Answer> GetAsync(string path) => Server.SendAsync(HttpMethod.Get, path, token: Token);

        public Task<Accounts.Answer> PostAsync(string path, object? content = null) => Server.SendAsync(HttpMethod.Post, path, content, Token);

        public Task<Accounts.Answer> CallAsync(Device other, string type = "audio", Guid? request = null, Guid? endCall = null) =>
            PostAsync("/api/v1/calls", new { requestId = request ?? Guid.NewGuid(), userId = other.User, type, endCall });

        public Task<Accounts.Answer> ActAsync(Guid call, string action) => PostAsync($"/api/v1/calls/{call}/{action}");

        public async Task<JsonElement> SituationAsync()
        {
            Accounts.Answer answer = await GetAsync("/api/v1/calls/current");
            Assert.Equal(HttpStatusCode.OK, answer.Status);
            return answer.Body;
        }

        public async Task<long> RevisionAsync() => (await SituationAsync()).GetProperty("revision").GetInt64();

        public async Task<string?> StateAsync() =>
            (await SituationAsync()).GetProperty("current") is { ValueKind: JsonValueKind.Object } call ? call.GetProperty("state").GetString() : null;

        public async Task<string?> StateAsync(Guid call) =>
            (await GetAsync($"/api/v1/calls/{call}")).Body.GetProperty("call").GetProperty("state").GetString();
    }
}
