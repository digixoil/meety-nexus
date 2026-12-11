using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Meety.Nexus.Server.Hosting;

namespace Meety.Nexus.IntegrationTests;

/// <summary>Clients that go on while a server is away: they repeat every request until they know what
/// became of it, and write down what they were told.</summary>
internal static class Persistence
{
    /// <summary>One person calls another and gives up, again and again, until the test has seen enough.</summary>
    /// <param name="caller">Who calls.</param>
    /// <param name="recipient">Who is called.</param>
    /// <param name="confirmed">Gets the calls that the server has confirmed.</param>
    /// <param name="enough">Ends it after the present call.</param>
    public static async Task CallAgainAndAgainAsync(Device caller, Device recipient, ConcurrentQueue<Guid> confirmed, CancellationToken enough)
    {
        while (!enough.IsCancellationRequested)
        {
            Guid request = Guid.NewGuid();
            Accounts.Answer started = await UntilKnownAsync(() => caller.CallAsync(recipient, request: request));
            Assert.Equal(HttpStatusCode.OK, started.Status);
            JsonElement call = started.Body.GetProperty("call");
            Guid id = call.GetProperty("id").GetGuid();
            confirmed.Enqueue(id);

            // The same request once more is the same call.
            Assert.Equal(id, (await UntilKnownAsync(() => caller.CallAsync(recipient, request: request))).Body.GetProperty("call").GetProperty("id").GetGuid());

            Accounts.Answer ended = await UntilKnownAsync(() => caller.ActAsync(id, "cancel"));
            Assert.Equal(HttpStatusCode.OK, ended.Status);
            Assert.Equal("cancelled", ended.Body.GetProperty("call").GetProperty("state").GetString());
        }
    }

    /// <summary>Until the work has gone on for a while, however fast the machine is.</summary>
    /// <param name="confirmed">The calls so far.</param>
    /// <param name="working">If it has failed, so does this.</param>
    public static async Task UntilMoreAsync(ConcurrentQueue<Guid> confirmed, Task working)
    {
        int wanted = confirmed.Count + 10;
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(60));
        while (confirmed.Count < wanted)
        {
            if (working.IsCompleted)
            {
                await working;
            }

            await Task.Delay(Random.Shared.Next(10, 60), limit.Token);
        }
    }

    public static async Task<Accounts.Answer> UntilKnownAsync(Func<Task<Accounts.Answer>> request)
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(60));
        while (true)
        {
            try
            {
                Accounts.Answer answer = await request();
                if (answer.Status is not HttpStatusCode.ServiceUnavailable)
                {
                    return answer;
                }

                Assert.Contains(answer.Type, (string[])[Problems.Busy, Problems.Unavailable, Problems.ResultUnknown]);
            }
            catch (HttpRequestException)
            {
                // Nobody is listening, or the connection broke.
            }

            await Task.Delay(50, limit.Token);
        }
    }

    /// <summary>Every confirmed call is there exactly once, has ended, and there is no other one.</summary>
    public static async Task AssertNothingLostAsync(string connection, IEnumerable<Guid> confirmed)
    {
        Guid[] expected = [.. confirmed.Order()];
        Assert.True(expected.Length > 20, $"Only {expected.Length} calls.");
        Assert.Equal(expected.Length, expected.Distinct().Count());
        string stored = await PostgresServer.ReadAsync<string>(connection, "SELECT coalesce(string_agg(id::text, ',' ORDER BY id), '') FROM calls WHERE state = 'cancelled'");
        Assert.Equal(expected.Select(id => id.ToString()).Order(StringComparer.Ordinal), stored.Split(',').Order(StringComparer.Ordinal));
        Assert.Equal(expected.Length, await PostgresServer.ReadAsync<long>(connection, "SELECT count(*) FROM calls"));
        Assert.Equal(0, await PostgresServer.ReadAsync<long>(connection, "SELECT count(*) FROM active_calls"));
    }
}
