using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Meetings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Meety.Nexus.IntegrationTests;

/// <summary>What Nexus expects of Meety, asked of the released Meety itself. All other tests use
/// <see cref="FakeMeety"/>.</summary>
public sealed class MeetyContractTests(PostgresServer postgres, MeetyServer meety) : IClassFixture<MeetyServer>
{
    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Calls_GetAMeeting_OrTheReasonWhyNot()
    {
        // A wrong key first, because afterwards Meety is full.
        ConcurrentQueue<string> logs = [];
        Assert.Equal(("failed", "unavailable", null), await CallAsync("a-wrong-key-0123456789-0123456789-0123456789", logs));
        Assert.Contains(logs, line => line.Contains("(status 401): the key in Nexus:Meety:ApiKey is wrong", StringComparison.Ordinal));

        (string state, string? failure, string? link) = await CallAsync();
        Assert.Equal(("ready", null), (state, failure));
        Assert.Matches($"^{MeetyServer.PublicUrl}/conference/[A-Za-z0-9_-]{{22}}\\?launch=[^&#]+$", link); // with the way to open it

        // Nobody has joined yet, but the meeting exists. One that does not exist has ended.
        await using RunningServer server = await RunningServer.StartAsync(await postgres.CreateDatabaseAsync(), configure: builder =>
        {
            meety.Configure(builder);
            builder.Logging.AddProvider(new LogCollector(logs));
        });
        MeetyClient client = server.Services.GetRequiredService<MeetyClient>();
        Assert.Equal(MeetingPresence.Running, (await client.LookForAsync(link!, Cancelled)).Presence);
        Assert.Equal(MeetingPresence.Over, (await client.LookForAsync($"{MeetyServer.PublicUrl}/conference/AAAAAAAAAAAAAAAAAAAAAA", Cancelled)).Presence);
        Assert.Equal((MeetingPresence.Unknown, "status 404"), await client.LookForAsync($"{MeetyServer.PublicUrl}/conference/no-key", Cancelled));

        foreach (CallRole role in (CallRole[])[CallRole.Caller, CallRole.Recipient, CallRole.Caller])
        {
            MediaCredentials? credentials = (await client.CredentialsAsync(link!, "Älva 👩‍👩‍👧 Öst", role, Cancelled)).Credentials;
            Assert.Equal((MeetyServer.MediaUrl, 300), (credentials?.ServerUrl, credentials?.ExpiresInSeconds));
        }

        Assert.Equal(new MediaCredentialsAnswer(null), await client.CredentialsAsync($"{MeetyServer.PublicUrl}/conference/AAAAAAAAAAAAAAAAAAAAAA", "Bob", CallRole.Caller, Cancelled));
        Assert.Equal(("failed", "noFreeMeeting", null), await CallAsync());
    }

    /// <summary>Meety creates nothing for a planned meeting: the link works only in its time.</summary>
    [Fact]
    public async Task PlannedMeeting_GetsALink_OrTheReasonWhyNot()
    {
        await using RunningServer server = await RunningServer.StartAsync(await postgres.CreateDatabaseAsync(), configure: builder => meety.Configure(builder));
        MeetyClient client = server.Services.GetRequiredService<MeetyClient>();
        DateTimeOffset start = DateTimeOffset.UtcNow.AddDays(2).ToOffset(TimeSpan.FromHours(1));
        PlanningAnswer planned = await client.ScheduleAsync(start, start.AddHours(1), Cancelled);
        Assert.Null(planned.Failure);
        Assert.Matches($"^{MeetyServer.PublicUrl}/conference/[A-Za-z0-9_.-]+$", planned.Link);

        Assert.Equal(PlanningFailure.InvalidTimes, (await client.ScheduleAsync(start, start.AddHours(13), Cancelled)).Failure);
        Assert.Equal(PlanningFailure.InvalidTimes, (await client.ScheduleAsync(start, start.AddHours(-1), Cancelled)).Failure);
    }

    [Fact]
    public async Task Description_NamesEverythingThatNexusUses()
    {
        JsonElement description = await DescriptionAsync();
        Assert.NotEmpty(description.GetProperty("info").GetProperty("version").GetString()!);
        JsonElement create = description.GetProperty("paths").GetProperty("/integration/v1/meetings").GetProperty("post");
        string request = create.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString()!;
        JsonElement options = description.GetProperty("components").GetProperty("schemas").GetProperty(request.Split('/')[^1]).GetProperty("properties");
        Assert.All((string[])["camera", "microphone", "joinDirectly", "closeOnLeave"], option => Assert.True(options.TryGetProperty(option, out _), option));

        JsonElement status = description.GetProperty("paths").GetProperty("/integration/v1/meetings/{key}").GetProperty("get").GetProperty("responses");
        Assert.Contains("running", status.GetProperty("200").ToString() + description.GetProperty("components").GetProperty("schemas"), StringComparison.Ordinal);
        Assert.True(status.TryGetProperty("503", out _));

        JsonElement plan = description.GetProperty("paths").GetProperty("/integration/v1/scheduled-meetings").GetProperty("post");
        string times = plan.GetProperty("requestBody").GetProperty("content").GetProperty("application/json").GetProperty("schema").GetProperty("$ref").GetString()!;
        JsonElement fields = description.GetProperty("components").GetProperty("schemas").GetProperty(times.Split('/')[^1]).GetProperty("properties");
        Assert.All((string[])["startsAt", "endsAt"], field => Assert.True(fields.TryGetProperty(field, out _), field));
        Assert.Contains("urn:meety:invalid-schedule", plan.GetProperty("responses").ToString(), StringComparison.Ordinal);
        Assert.True(plan.GetProperty("responses").TryGetProperty("404", out _));

        // This Meety is never busy and always has its LiveKit, so only the description can say these.
        JsonElement unavailable = create.GetProperty("responses").GetProperty("503");
        Assert.True(unavailable.GetProperty("headers").TryGetProperty("Retry-After", out _));
        string meaning = unavailable.GetProperty("description").GetString()!;
        Assert.All(
            (string[])["urn:meety:server-busy", "urn:meety:capacity-reached", "urn:meety:media-unavailable"],
            type => Assert.Contains(type, meaning, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Description_NamesMediaCredentials()
    {
        JsonElement description = await DescriptionAsync();
        JsonElement give = description.GetProperty("paths").GetProperty("/integration/v1/meetings/{key}/media-credentials").GetProperty("post");
        string schemas = description.GetProperty("components").GetProperty("schemas").ToString();
        Assert.All(
            (string[])["displayName", "participant", "serverUrl", "accessToken", "expiresInSeconds"],
            field => Assert.Contains($"\"{field}\"", schemas, StringComparison.Ordinal));
        string answers = give.GetProperty("responses").ToString();
        Assert.All(
            (string[])["urn:meety:conference-not-found", "urn:meety:conference-full", "urn:meety:server-busy"],
            type => Assert.Contains(type, answers, StringComparison.Ordinal));
    }

    /// <summary>The dashboard asks without the key, so it cannot use up the attempts that Meety allows.</summary>
    [Fact]
    public async Task Check_FindsVersionAndIntegrationApi()
    {
        await using RunningServer server = await RunningServer.StartAsync(await postgres.CreateDatabaseAsync(), configure: builder => meety.Configure(builder));
        MeetyState state = await server.Services.GetRequiredService<MeetyClient>().CheckAsync(Cancelled);
        Assert.Equal((true, true), (state.Reachable, state.IntegrationApi));
        Assert.Matches("^[0-9]+\\.[0-9]+\\.[0-9]+", state.Version);
    }

    private async Task<JsonElement> DescriptionAsync()
    {
        using HttpClient client = new() { BaseAddress = meety.Address };
        using HttpResponseMessage response = await client.GetAsync(new Uri("/integration/openapi/v1.json", UriKind.Relative), Cancelled);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // also without a key
        return await response.Content.ReadFromJsonAsync<JsonElement>(Cancelled);
    }

    private async Task<(string State, string? Failure, string? Link)> CallAsync(string? key = null, ConcurrentQueue<string>? logs = null)
    {
        await using Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder =>
        {
            if (key is null)
            {
                meety.Configure(builder);
            }
            else
            {
                meety.Configure(builder, key);
            }

            builder.Logging.AddProvider(new LogCollector(logs ?? []));
        });
        Guid id = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
        await scene.Bob.ActAsync(id, "accept");
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(30));
        while (true)
        {
            JsonElement call = (await scene.Alice.GetAsync($"/api/v1/calls/{id}")).Body.GetProperty("call");
            string state = call.GetProperty("state").GetString()!;
            if (state is not "provisioning")
            {
                Accounts.Answer joined = await scene.Bob.ActAsync(id, "join");
                return (state, call.TryGetProperty("failure", out JsonElement failure) ? failure.GetString() : null,
                    joined.Status is HttpStatusCode.OK ? joined.Body.GetProperty("url").GetString() : null);
            }

            await Task.Delay(50, limit.Token);
        }
    }
}
