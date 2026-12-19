using System.Net;
using System.Text.Json;
using Meety.Nexus.Server.Accounts;
using Microsoft.Extensions.DependencyInjection;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Who sees that somebody is connected.</summary>
public sealed class PresenceTests(PostgresServer postgres)
{
    [Fact]
    public async Task OnlyPeopleWhoSavedEachOther_SeeEachOther()
    {
        await using Scene scene = await SceneAsync();
        await using Listener alice = await scene.Alice.ListenAsync();
        await using Listener bob = await scene.Bob.ListenAsync();
        await using Listener carol = await scene.Carol.ListenAsync();
        await SaveAsync(scene.Alice, scene.Bob);
        await SaveAsync(scene.Carol, scene.Bob);
        await SettledAsync(scene);
        foreach (Device person in (Device[])[scene.Alice, scene.Bob, scene.Carol])
        {
            Assert.Empty(await ConnectedAsync(person)); // Saved by one side only.
        }

        await SaveAsync(scene.Bob, scene.Alice);
        await UntilPresenceAsync(alice);
        Assert.Equal([scene.Bob.User], await ConnectedAsync(scene.Alice));
        Assert.Equal([scene.Alice.User], await ConnectedAsync(scene.Bob));
        Assert.Empty(await ConnectedAsync(scene.Carol));

        // Whoever removes somebody is not seen any more either.
        await scene.Bob.DeleteAsync($"/api/v1/directory/{scene.Alice.User}");
        await UntilPresenceAsync(alice);
        Assert.Empty(await ConnectedAsync(scene.Alice));
        Assert.Empty(await ConnectedAsync(scene.Bob));
    }

    [Fact]
    public async Task ComingAndGoing_IsTold_ButNotAReconnect_NorASecondDevice()
    {
        await using Scene scene = await SceneAsync();
        Device phone = await scene.SecondDeviceAsync("bob", scene.Bob);
        await SaveAsync(scene.Alice, scene.Bob);
        await SaveAsync(scene.Bob, scene.Alice);
        await SettledAsync(scene); // That they saved each other is told before she listens.
        await using Listener alice = await scene.Alice.ListenAsync();
        Assert.Empty(await ConnectedAsync(scene.Alice));

        Listener first = await scene.Bob.ListenAsync();
        await UntilPresenceAsync(alice);
        Assert.Equal([scene.Bob.User], await ConnectedAsync(scene.Alice));

        await first.DisposeAsync();
        Listener again = await scene.Bob.ListenAsync();
        Listener second = await phone.ListenAsync();
        await again.DisposeAsync();
        await SettledAsync(scene); // Longer than the grace.
        Assert.Equal([scene.Bob.User], await ConnectedAsync(scene.Alice));

        await second.DisposeAsync();
        await UntilPresenceAsync(alice); // The first one since he came: nothing was told in between.
        Assert.Empty(await ConnectedAsync(scene.Alice));
    }

    [Fact]
    public async Task WhoeverHides_LooksLikeSomebodyWhoIsNotThere()
    {
        await using Scene scene = await SceneAsync();
        await SaveAsync(scene.Alice, scene.Bob);
        await SaveAsync(scene.Bob, scene.Alice);
        Listener bob = await scene.Bob.ListenAsync();
        await scene.Server.UntilAsync(async () => (await ConnectedAsync(scene.Alice)).Length == 1);
        await SettledAsync(scene); // What has happened so far is told before she listens.
        await using Listener alice = await scene.Alice.ListenAsync();
        await scene.Server.UntilAsync(async () => (await ConnectedAsync(scene.Bob)).Length == 1);

        Assert.Equal(HttpStatusCode.NoContent, (await scene.Bob.PatchAsync("/api/v1/account", new { showsPresence = false })).Status);
        await UntilPresenceAsync(alice);
        Assert.Empty(await ConnectedAsync(scene.Alice));
        Assert.Equal([scene.Alice.User], await ConnectedAsync(scene.Bob));
        Assert.False((await scene.Bob.GetAsync("/api/v1/account")).Body.GetProperty("showsPresence").GetBoolean());

        // His coming and going is not even told as an event without content.
        await bob.DisposeAsync();
        await SettledAsync(scene);
        await using Listener back = await scene.Bob.ListenAsync();
        await SettledAsync(scene);
        await scene.Carol.CallAsync(scene.Alice);
        Assert.StartsWith("call ", await alice.NextAsync(), StringComparison.Ordinal);

        await scene.Bob.PatchAsync("/api/v1/account", new { showsPresence = true });
        await UntilPresenceAsync(alice);
        Assert.Equal([scene.Bob.User], await ConnectedAsync(scene.Alice));
    }

    [Fact]
    public async Task DisabledUser_IsNotSeen()
    {
        await using Scene scene = await SceneAsync();
        await SaveAsync(scene.Alice, scene.Bob);
        await SaveAsync(scene.Bob, scene.Alice);
        await using Listener bob = await scene.Bob.ListenAsync();
        await scene.Server.UntilAsync(async () => (await ConnectedAsync(scene.Alice)).Length == 1);
        await scene.Server.CommandAsync("user", "disable", "bob");
        Assert.Empty(await ConnectedAsync(scene.Alice)); // At once, without the grace.
    }

    [Fact]
    public async Task SwitchedOff_NobodyIsSeen()
    {
        await using Scene scene = await SceneAsync("--Nexus:Accounts:Presence=false");
        await SaveAsync(scene.Alice, scene.Bob);
        await SaveAsync(scene.Bob, scene.Alice);
        await using Listener bob = await scene.Bob.ListenAsync();
        await SettledAsync(scene);
        Assert.Empty(await ConnectedAsync(scene.Alice));
        Assert.False((await scene.Alice.GetAsync("/api/v1/account")).Body.GetProperty("features").GetProperty("presence").GetBoolean());

        // Nobody looks, so nothing waits to be told: saving and removing each other leaves no trace.
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Carol.PutAsync($"/api/v1/directory/{scene.Alice.User}")).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.PutAsync($"/api/v1/directory/{scene.Carol.User}")).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await scene.Alice.DeleteAsync($"/api/v1/directory/{scene.Bob.User}")).Status);
        Assert.Equal(0, scene.Server.Services.GetRequiredService<PresenceService>().Waiting);
    }

    [Fact]
    public async Task SwitchedOn_ThoseToTell_AreToldAndForgotten()
    {
        await using Scene scene = await SceneAsync();
        await SaveAsync(scene.Alice, scene.Bob);
        await using Listener alice = await scene.Alice.ListenAsync();
        await SaveAsync(scene.Bob, scene.Alice); // now they see each other
        await UntilPresenceAsync(alice);
        await scene.Server.UntilAsync(() => Task.FromResult(scene.Server.Services.GetRequiredService<PresenceService>().Waiting == 0));
    }

    private static async Task SaveAsync(Device owner, Device person) =>
        Assert.Equal(HttpStatusCode.NoContent, (await owner.PutAsync($"/api/v1/directory/{person.User}")).Status);

    private static async Task<Guid[]> ConnectedAsync(Device device) =>
        [.. (await device.GetAsync("/api/v1/presence")).Body.GetProperty("users").EnumerateArray().Select((JsonElement user) => user.GetGuid())];

    private static async Task UntilPresenceAsync(Listener listener)
    {
        string? text;
        do
        {
            text = await listener.NextAsync();
            Assert.NotNull(text);
        }
        while (text != "presence {}");
    }

    /// <summary>Long enough for several rounds and the grace.</summary>
    private static Task SettledAsync(Scene scene)
    {
        PresenceTimes times = scene.Server.Services.GetRequiredService<PresenceTimes>();
        return Task.Delay((times.Grace + times.Round) * 2, TestContext.Current.CancellationToken);
    }

    private async Task<Scene> SceneAsync(params string[] arguments) => await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder =>
        builder.Services.AddSingleton(new PresenceTimes { Round = TimeSpan.FromMilliseconds(50), Grace = TimeSpan.FromMilliseconds(500) }), arguments);
}
