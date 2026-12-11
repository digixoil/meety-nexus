using System.Net;
using System.Text.Json;
using Meety.Nexus.Server.Hosting;
using Microsoft.Extensions.Configuration;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Several devices act on the same call at the same moment. Each pair runs in both orders,
/// because each order is right and must leave one clear result.</summary>
public sealed class RaceTests(PostgresServer postgres)
{
    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    /// <param name="first">Who does what first. Bob's phone is his second device.</param>
    /// <param name="second">Who does what next, while the first has not finished yet.</param>
    /// <param name="state">The call afterwards.</param>
    /// <param name="secondCounts">Whether the second one gets what they want.</param>
    [Theory]
    [InlineData("bob accept", "phone accept", "provisioning", false)]
    [InlineData("phone accept", "bob accept", "provisioning", false)]
    [InlineData("bob accept", "phone decline", "provisioning", false)]
    [InlineData("phone decline", "bob accept", "declined", false)]
    [InlineData("bob accept", "alice cancel", "cancelled", true)]
    [InlineData("alice cancel", "bob accept", "cancelled", false)]
    [InlineData("bob decline", "alice cancel", "declined", false)]
    [InlineData("alice cancel", "bob decline", "cancelled", false)]
    [InlineData("bob ringing", "phone ringing", "ringing", true)]
    [InlineData("bob ringing", "alice cancel", "cancelled", true)]
    [InlineData("alice cancel", "bob ringing", "cancelled", false)]
    [InlineData("bob ringing", "phone accept", "provisioning", true)]
    [InlineData("phone accept", "bob ringing", "provisioning", false)]
    [InlineData("phone decline", "bob ringing", "declined", false)]
    [InlineData("bob accept", "phone hang-up", "cancelled", true)]
    [InlineData("alice cancel", "phone hang-up", "cancelled", true)]
    public async Task TwoActions_OneAfterTheOther(string first, string second, string state, bool secondCounts)
    {
        await using Scene scene = await SceneAsync();
        Device phone = await scene.SecondDeviceAsync("bob", scene.Bob);
        Guid id = Id(await scene.Alice.CallAsync(scene.Bob));
        long before = await scene.Alice.RevisionAsync();

        (Accounts.Answer won, Accounts.Answer then) = await InOrderAsync(
            scene, HeldUpBy(first), () => ActAsync(first), () => ActAsync(second));

        Assert.Equal(HttpStatusCode.OK, won.Status);
        Assert.Equal(secondCounts ? (HttpStatusCode.OK, null) : (HttpStatusCode.Conflict, Problems.CallMovedOn), (then.Status, then.Type));
        Assert.Equal((id, state), (Id(then), State(then))); // Also whoever lost knows at once how it stands.
        bool over = state is not ("ringing" or "provisioning");
        foreach (Device device in (Device[])[scene.Alice, scene.Bob, phone])
        {
            Assert.Equal((state, over ? null : state), (await device.StateAsync(id), await device.StateAsync()));
        }

        // Each change counted once, for both people, and only a call that is open keeps them busy.
        int changes = won.Body.GetProperty("revision").GetInt64() == then.Body.GetProperty("revision").GetInt64() ? 1 : 2;
        Assert.Equal(then.Body.GetProperty("call").GetProperty("version").GetInt32() - 1, changes);
        Assert.Equal((before + changes, before + changes), (await scene.Alice.RevisionAsync(), await scene.Bob.RevisionAsync()));
        Assert.Equal(over ? 0L : 2L, await scene.CountAsync("active_calls"));

        Task<Accounts.Answer> ActAsync(string what) => Who(what).ActAsync(id, what.Split(' ')[1]);
        Device Who(string what) => what.Split(' ')[0] switch { "alice" => scene.Alice, "bob" => scene.Bob, _ => phone };
        Guid HeldUpBy(string what) => what.StartsWith("alice", StringComparison.Ordinal) ? scene.Bob.User : scene.Alice.User;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BothHangUp_TheCallEndsOnce(bool aliceFirst)
    {
        await using Scene scene = await SceneAsync();
        Guid id = Id(await scene.Alice.CallAsync(scene.Bob));
        await scene.Bob.ActAsync(id, "accept");
        await scene.MakeReadyAsync(id);
        (Device first, Device second) = aliceFirst ? (scene.Alice, scene.Bob) : (scene.Bob, scene.Alice);
        (Accounts.Answer one, Accounts.Answer two) = await InOrderAsync(
            scene, second.User, () => first.ActAsync(id, "hang-up"), () => second.ActAsync(id, "hang-up"));
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK, "ended", "ended"), (one.Status, two.Status, State(one), State(two)));
        Assert.Equal(one.Body.GetProperty("call").GetProperty("version").GetInt32(), two.Body.GetProperty("call").GetProperty("version").GetInt32());
    }

    [Theory]
    [InlineData(true, "audio")]
    [InlineData(false, "audio")]
    [InlineData(true, "video")]
    [InlineData(false, "video")]
    public async Task TwoCallEachOther_TheFirstCallStays(bool aliceFirst, string secondType)
    {
        await using Scene scene = await SceneAsync();
        (Device first, Device second) = aliceFirst ? (scene.Alice, scene.Bob) : (scene.Bob, scene.Alice);
        (Accounts.Answer one, Accounts.Answer two) = await InOrderAsync(
            scene, second.User, () => first.CallAsync(second), () => second.CallAsync(first, secondType));

        Assert.Equal((HttpStatusCode.OK, "connecting"), (one.Status, State(one)));
        if (secondType is "audio")
        {
            Assert.Equal((HttpStatusCode.OK, Id(one), "provisioning"), (two.Status, Id(two), State(two)));
        }
        else
        {
            // Nobody's camera goes on because of a call that they did not see. The second one can answer it now.
            Assert.Equal((HttpStatusCode.Conflict, Problems.InACall), (two.Status, two.Type));
            Assert.Equal(Id(one), two.Body.GetProperty("current").GetProperty("id").GetGuid());
            Assert.Equal(HttpStatusCode.OK, (await second.ActAsync(Id(one), "accept")).Status);
        }

        Assert.Equal((1L, "provisioning"), (await scene.CountAsync("calls"), await first.StateAsync()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SomebodyIsCalledAndCallsSomebodyElse_OnlyTheFirstCallRings(bool calledFirst)
    {
        await using Scene scene = await SceneAsync();
        Func<Task<Accounts.Answer>> called = () => scene.Alice.CallAsync(scene.Bob);
        Func<Task<Accounts.Answer>> calls = () => scene.Bob.CallAsync(scene.Carol);
        (Accounts.Answer first, Accounts.Answer second) = await InOrderAsync(scene, scene.Bob.User, calledFirst ? called : calls, calledFirst ? calls : called);

        Assert.Equal((HttpStatusCode.OK, "connecting"), (first.Status, State(first)));
        if (calledFirst)
        {
            Assert.Equal((HttpStatusCode.Conflict, Problems.InACall), (second.Status, second.Type));
            Assert.Null(await scene.Carol.StateAsync());
        }
        else
        {
            Assert.Equal((HttpStatusCode.OK, "busy"), (second.Status, State(second)));
            Assert.Null(await scene.Alice.StateAsync());
        }

        Assert.Equal((Id(first), 2L), ((await scene.Bob.SituationAsync()).GetProperty("current").GetProperty("id").GetGuid(), await scene.CountAsync("active_calls")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ForgottenCallIsHungUpWhileItsOwnerStartsTheNextOne_BothCount(bool nextFirst)
    {
        await using Scene scene = await SceneAsync();
        Guid forgotten = Id(await scene.Alice.CallAsync(scene.Bob));
        await scene.Bob.ActAsync(forgotten, "accept");
        await scene.MakeReadyAsync(forgotten);
        Func<Task<Accounts.Answer>> next = () => scene.Alice.CallAsync(scene.Carol, endCall: forgotten);
        Func<Task<Accounts.Answer>> hangUp = () => scene.Bob.ActAsync(forgotten, "hang-up");
        (Accounts.Answer one, Accounts.Answer two) = await InOrderAsync(
            scene, nextFirst ? scene.Bob.User : scene.Alice.User, nextFirst ? next : hangUp, nextFirst ? hangUp : next);
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (one.Status, two.Status));
        Assert.Equal(("connecting", "connecting", null), (await scene.Alice.StateAsync(), await scene.Carol.StateAsync(), await scene.Bob.StateAsync()));
        Assert.Equal("ended", await scene.Bob.StateAsync(forgotten));
    }

    [Fact]
    public async Task AcceptJustBeforeTheDeadline_Wins()
    {
        await using Scene scene = await SceneAsync();
        Guid id = Id(await scene.Alice.CallAsync(scene.Bob));
        scene.Clock.Forward(TimeSpan.FromSeconds(16)); // of 20
        Assert.Equal((HttpStatusCode.OK, "provisioning"), await StatusAndStateAsync(scene.Bob.ActAsync(id, "accept")));
    }

    [Fact]
    public async Task RingingReportAfterTheEnd_SaysHowTheCallEnded()
    {
        await using Scene scene = await SceneAsync();
        Guid id = Id(await scene.Alice.CallAsync(scene.Bob));
        await scene.Alice.ActAsync(id, "cancel");
        Accounts.Answer late = await scene.Bob.ActAsync(id, "ringing");
        Assert.Equal((HttpStatusCode.Conflict, Problems.CallMovedOn, "cancelled"), (late.Status, late.Type, State(late)));
        Assert.Equal(JsonValueKind.Null, late.Body.GetProperty("current").ValueKind);
    }

    [Fact]
    public async Task SomebodyElseHoldsTheLockForTooLong_TheRequestCanBeRepeated()
    {
        await using Scene scene = await SceneAsync();
        Guid id = Id(await scene.Alice.CallAsync(scene.Bob));
        await scene.Server.Changes.RunAsync([scene.Alice.User], async _ =>
        {
            Accounts.Answer busy = await scene.Bob.ActAsync(id, "accept");
            Assert.Equal((HttpStatusCode.ServiceUnavailable, Problems.Busy), (busy.Status, busy.Type));
            Assert.NotNull(busy.Headers.RetryAfter);
            return true;
        }, Cancelled);
        Assert.Equal("connecting", await scene.StoredStateAsync(id));
        Assert.Equal((HttpStatusCode.OK, "provisioning"), await StatusAndStateAsync(scene.Bob.ActAsync(id, "accept")));
    }

    /// <summary>Both requests run at the same time, and the first one decides first.</summary>
    /// <param name="scene">The people.</param>
    /// <param name="held">Not the one who acts first: they get their own lock and queue up here, as the
    /// first one. Then the second one queues up behind them.</param>
    /// <param name="first">Decides first.</param>
    /// <param name="second">Finds what the first one has left.</param>
    private static async Task<(Accounts.Answer First, Accounts.Answer Second)> InOrderAsync(
        Scene scene, Guid held, Func<Task<Accounts.Answer>> first, Func<Task<Accounts.Answer>> second)
    {
        Task<Accounts.Answer>[] requests = [];
        await scene.Server.Changes.RunAsync([held], async _ =>
        {
            Task<Accounts.Answer> one = first();
            await scene.UntilSomebodyWaitsAsync();
            Task<Accounts.Answer> two = second();
            await scene.UntilSomebodyWaitsAsync(2);
            requests = [one, two];
            return true;
        }, Cancelled);
        return (await requests[0], await requests[1]);
    }

    private static Guid Id(Accounts.Answer answer) => answer.Body.GetProperty("call").GetProperty("id").GetGuid();

    private static string? State(Accounts.Answer answer) => answer.Body.GetProperty("call").GetProperty("state").GetString();

    private static async Task<(HttpStatusCode Status, string? State)> StatusAndStateAsync(Task<Accounts.Answer> request)
    {
        Accounts.Answer answer = await request;
        return (answer.Status, State(answer));
    }

    private async Task<Scene> SceneAsync() => await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder =>
    {
        RunningServer.WithoutBackgroundWork(builder);
        builder.Configuration.AddInMemoryCollection([new("Nexus:Accounts:EnrolmentsPerMinute", "100")]);
    });
}
