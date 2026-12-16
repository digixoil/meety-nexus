using System.Net;
using System.Text.Json;
using Meety.Nexus.Server.Hosting;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Meetings that users create without a call.</summary>
public sealed class OwnMeetingTests(PostgresServer postgres)
{
    [Fact]
    public async Task User_GetsAnOrdinaryMeeting_AndNexusKeepsNothing()
    {
        await using FakeMeety meety = await FakeMeety.StartAsync();
        await using Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), meety.Configure);
        long revision = await scene.Alice.RevisionAsync();
        Accounts.Answer created = await scene.Alice.PostAsync("/api/v1/meetings");
        Assert.Equal((HttpStatusCode.Created, $"{FakeMeety.PublicUrl}/conference/meeting-1"), (created.Status, created.Body.GetProperty("url").GetString()));
        Assert.Single(created.Body.EnumerateObject());

        // Nobody's camera is switched on by a link that is passed on.
        string request = Assert.Single(meety.Requests);
        JsonElement options = JsonSerializer.Deserialize<JsonElement>(request[(request.IndexOf('[', StringComparison.Ordinal) + 1)..^1]);
        Assert.All(options.EnumerateObject(), option => Assert.False(option.Value.GetBoolean()));

        Assert.Equal((revision, 0L), (await scene.Alice.RevisionAsync(), await scene.CountAsync("calls")));
        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.CallAsync(scene.Alice)).Status); // Not busy.
        Assert.Equal("connecting", await scene.Alice.StateAsync());
    }

    [Fact]
    public async Task Refusals_AreToldApart()
    {
        await using FakeMeety meety = await FakeMeety.StartAsync();
        await using Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), meety.Configure, ["--Nexus:Meetings:PerHour=3"]);
        meety.Answer = FakeMeety.Problem(503, "urn:meety:capacity-reached");
        await ExpectAsync(scene.Alice, HttpStatusCode.ServiceUnavailable, Problems.NoFreeMeeting);
        meety.Answer = FakeMeety.Problem(401, null);
        await ExpectAsync(scene.Alice, HttpStatusCode.ServiceUnavailable, Problems.Unavailable);
        meety.Answer = FakeMeety.Created("https://elsewhere.test/conference/meeting");
        await ExpectAsync(scene.Alice, HttpStatusCode.ServiceUnavailable, Problems.Unavailable);
        Assert.Equal(3, meety.Requests.Count);

        meety.Answer = null;
        await ExpectAsync(scene.Alice, HttpStatusCode.TooManyRequests, Problems.TooManyRequests);
        Assert.Equal(HttpStatusCode.Created, (await scene.Bob.PostAsync("/api/v1/meetings")).Status);
    }

    [Fact]
    public async Task SwitchedOff_OnlyCallsHaveMeetings()
    {
        await using FakeMeety meety = await FakeMeety.StartAsync();
        await using Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), meety.Configure, ["--Nexus:Meetings:OnRequest=false"]);
        await ExpectAsync(scene.Alice, HttpStatusCode.Forbidden, Problems.SwitchedOff);
        Assert.Empty(meety.Requests);
        Assert.False((await scene.Alice.GetAsync("/api/v1/account")).Body.GetProperty("features").GetProperty("meetings").GetBoolean());
    }

    private static async Task ExpectAsync(Device device, HttpStatusCode status, string type)
    {
        Accounts.Answer answer = await device.PostAsync("/api/v1/meetings");
        Assert.Equal((status, type), (answer.Status, answer.Type));
    }
}
