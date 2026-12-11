using System.Net;
using System.Text.Json;
using Meety.Nexus.Server.Hosting;

namespace Meety.Nexus.IntegrationTests;

/// <summary>The people whom a user has chosen to find again quickly.</summary>
public sealed class DirectoryTests(PostgresServer postgres)
{
    [Fact]
    public async Task EveryUserHasADirectoryOfTheirOwn_AndCallsFromIt()
    {
        await using Scene scene = await SceneAsync();
        await using Listener phone = await (await scene.SecondDeviceAsync("alice", scene.Alice)).ListenAsync();
        (long alice, long bob) = (await scene.Alice.RevisionAsync(), await scene.Bob.RevisionAsync());
        Assert.Empty(await NamesAsync(scene.Alice));

        Assert.Equal(HttpStatusCode.NoContent, (await AddAsync(scene.Alice, scene.Carol.User)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await AddAsync(scene.Alice, scene.Bob.User)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await AddAsync(scene.Alice, scene.Bob.User)).Status);
        await phone.UntilRevisionAsync(alice + 2); // Her other devices learn about it.
        Assert.Equal(["Bob Berg", "Carol Dahl"], await NamesAsync(scene.Alice));
        Assert.Empty(await NamesAsync(scene.Bob));
        Assert.Equal((alice + 2, bob), (await scene.Alice.RevisionAsync(), await scene.Bob.RevisionAsync())); // Bob learns nothing.

        JsonElement first = (await ListAsync(scene.Alice))[0];
        Assert.Equal(("bob", true), (first.GetProperty("loginName").GetString(), first.GetProperty("canCall").GetBoolean()));
        Assert.Equal(HttpStatusCode.OK, (await scene.Alice.CallAsync(scene.Bob with { User = first.GetProperty("id").GetGuid() })).Status);

        Assert.Equal(HttpStatusCode.NoContent, (await RemoveAsync(scene.Alice, scene.Bob.User)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await RemoveAsync(scene.Alice, scene.Bob.User)).Status);
        Assert.Equal(["Carol Dahl"], await NamesAsync(scene.Alice));
    }

    [Fact]
    public async Task OnlyPeopleWhoCanBeFound_AreAdded()
    {
        await using Scene scene = await SceneAsync();
        await AddAsync(scene.Alice, scene.Carol.User);
        await PostgresServer.ExecuteAsync(scene.Connection, "UPDATE users SET disabled = true WHERE login_key IN ('bob', 'carol')");
        foreach (Guid nobody in (Guid[])[scene.Alice.User, scene.Bob.User, Guid.NewGuid()])
        {
            Accounts.Answer refused = await AddAsync(scene.Alice, nobody);
            Assert.Equal((HttpStatusCode.NotFound, Problems.UserNotFound), (refused.Status, refused.Type));
        }

        Assert.False(Assert.Single(await ListAsync(scene.Alice)).GetProperty("canCall").GetBoolean()); // She can come back.
    }

    [Fact]
    public async Task TwoAddEachOtherAtTheSameMoment()
    {
        await using Scene scene = await SceneAsync();
        Accounts.Answer[] answers = await Task.WhenAll(Enumerable.Range(0, 10).Select(number =>
            number % 2 == 0 ? AddAsync(scene.Alice, scene.Bob.User) : AddAsync(scene.Bob, scene.Alice.User)));
        Assert.All(answers, answer => Assert.Equal(HttpStatusCode.NoContent, answer.Status));
        Assert.Equal(2L, await scene.CountAsync("directory"));
    }

    private static Task<Accounts.Answer> AddAsync(Device device, Guid user) =>
        device.Server.SendAsync(HttpMethod.Put, $"/api/v1/directory/{user}", token: device.Token);

    private static Task<Accounts.Answer> RemoveAsync(Device device, Guid user) =>
        device.Server.SendAsync(HttpMethod.Delete, $"/api/v1/directory/{user}", token: device.Token);

    private static async Task<JsonElement[]> ListAsync(Device device) =>
        [.. (await device.GetAsync("/api/v1/directory")).Body.GetProperty("users").EnumerateArray()];

    private static async Task<string?[]> NamesAsync(Device device) =>
        [.. (await ListAsync(device)).Select(user => user.GetProperty("displayName").GetString())];

    private async Task<Scene> SceneAsync() => await Scene.CreateAsync(await postgres.CreateDatabaseAsync());
}
