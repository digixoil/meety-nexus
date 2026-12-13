using System.Collections.Concurrent;
using System.Text.Json;
using Meety.Nexus.Server.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Runs alone, after the others, so that neither disturbs the other.</summary>
[CollectionDefinition(nameof(LoadTests), DisableParallelization = true)]
[Collection(nameof(LoadTests))]
public sealed class LoadTests(PostgresServer postgres)
{
    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    /// <summary>Twelve people with two devices each call each other and answer at random, all at once.</summary>
    [Fact(Skip = "Switched off by NEXUS_IT_SKIP (load)", SkipType = typeof(TestGroups), SkipUnless = nameof(TestGroups.Load))]
    public async Task ManyAtOnce_NobodySeesAFailure_AndEveryCallEnds()
    {
        ConcurrentQueue<string> logs = [];
        await using Scene scene = await Scene.CreateAsync(await postgres.CreateDatabaseAsync(), builder =>
        {
            RunningServer.WithoutBackgroundWork(builder);
            builder.Logging.AddProvider(new LogCollector(logs));
            builder.Configuration.AddInMemoryCollection([new("Nexus:Calls:StartsPerMinute", "10000"), new("Nexus:Accounts:EnrolmentsPerMinute", "1000")]);
        });
        List<Device> devices = [];
        for (int person = 0; person < 12; person++)
        {
            Device first = await scene.SignInAsync($"person{person}");
            devices.AddRange([first, await scene.SecondDeviceAsync($"person{person}", first)]);
        }

        int starts = 0;
        int busy = 0;
        ConcurrentDictionary<string, int> results = new();
        await Task.WhenAll(devices.Select((device, number) => Task.Run(async () =>
        {
            Random random = new(number);
            long revision = 0;
            for (int step = 0; step < 60; step++)
            {
                JsonElement now = await device.SituationAsync();
                long seen = now.GetProperty("revision").GetInt64();
                Assert.True(seen >= revision, "The revision went back.");
                revision = seen;
                Accounts.Answer answer;
                if (now.GetProperty("current") is { ValueKind: JsonValueKind.Object } call)
                {
                    string[] actions = call.GetProperty("role").GetString() is "caller"
                        ? ["cancel", "cancel", "hang-up"]
                        : ["ringing", "ringing", "accept", "accept", "decline", "hang-up"];
                    answer = await device.ActAsync(call.GetProperty("id").GetGuid(), actions[random.Next(actions.Length)]);
                }
                else
                {
                    Device other = devices[random.Next(devices.Count)];
                    if (other.User == device.User)
                    {
                        continue;
                    }

                    Interlocked.Increment(ref starts);
                    answer = await device.CallAsync(other, random.Next(2) == 0 ? "audio" : "video");
                }

                // A client repeats this as well.
                if (answer.Type is Problems.Busy)
                {
                    Interlocked.Increment(ref busy);
                    continue;
                }

                results.AddOrUpdate($"{(int)answer.Status} {answer.Type}", 1, (_, count) => count + 1);
            }
        }, Cancelled)));

        string summary = string.Join(", ", results.OrderBy(result => result.Key, StringComparer.Ordinal).Select(result => $"{result.Key}: {result.Value}"));
        TestContext.Current.TestOutputHelper?.WriteLine($"{summary}, busy: {busy}");
        Assert.True(results.Keys.All(result => result is "200 " or $"409 {Problems.CallMovedOn}" or $"409 {Problems.InACall}"), summary);
        Assert.True(busy <= results.Values.Sum() / 100, $"{busy} times busy.");
        Assert.True(starts > 100, $"Only {starts} calls.");

        // The order of the locks is right. Otherwise PostgreSQL would have broken deadlocks, and the server repeated the changes.
        Assert.DoesNotContain(logs, line => line.Contains("Repeating a change", StringComparison.Ordinal));

        Assert.Equal(0, await PostgresServer.ReadAsync<long>(scene.Connection, """
            SELECT count(*) FROM calls c WHERE (c.deadline IS NOT NULL) <> (2 = (SELECT count(*) FROM active_calls a WHERE a.call_id = c.id))
            """));
        scene.Clock.Forward(TimeSpan.FromHours(3));
        foreach (Device device in devices)
        {
            Assert.Null(await device.StateAsync());
        }

        Assert.Equal((0L, 0L), (await scene.CountAsync("active_calls"), await PostgresServer.ReadAsync<long>(scene.Connection, "SELECT count(*) FROM calls WHERE deadline IS NOT NULL")));
    }
}
