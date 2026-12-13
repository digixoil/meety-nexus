using System.Collections.Concurrent;
using System.Net;
using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Meety.Nexus.IntegrationTests;

/// <summary>PostgreSQL crashes and recovers while Nexus goes on. Runs alone, because all tests share it.</summary>
[CollectionDefinition(nameof(DatabaseRestartTests), DisableParallelization = true)]
[Collection(nameof(DatabaseRestartTests))]
public sealed class DatabaseRestartTests(PostgresServer postgres)
{
    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    [Fact(Skip = "Switched off by NEXUS_IT_SKIP (crash)", SkipType = typeof(TestGroups), SkipUnless = nameof(TestGroups.Crash))]
    public async Task Calls_GoOn_AndClientsAreToldToLookAgain()
    {
        await using FakeMeety meety = await FakeMeety.StartAsync();
        await using Scene scene = await Scene.CreateAsync(await DatabaseAsync(), meety.Configure);
        Guid id = (await scene.Alice.CallAsync(scene.Bob)).Body.GetProperty("call").GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.ActAsync(id, "ringing")).Status);
        string before = await scene.Bob.TimelessSituationAsync();
        await using Listener stream = await scene.Bob.ListenAsync();
        Ownership ownership = scene.Server.Owner.Current!;

        await postgres.CrashAsync();
        Assert.Null(await stream.NextAsync());
        await scene.Server.UntilAsync(() => scene.Server.Owner.Current is { } current && current != ownership);

        Assert.Equal(HttpStatusCode.OK, await scene.Server.StatusAsync("/health/ready"));
        await using Listener again = await scene.Bob.ListenAsync();
        Assert.Equal(before, await scene.Bob.TimelessSituationAsync());
        Assert.Equal(HttpStatusCode.OK, (await scene.Bob.ActAsync(id, "accept")).Status);
        while (await scene.Alice.StateAsync(id) != "ready")
        {
            await Task.Delay(20, Cancelled);
        }
    }

    /// <summary>After a crash PostgreSQL gives the ID of a lost transaction to a new one. Asked about the
    /// lost one, it answers "committed" as soon as the new one is. This happens only if nothing of the lost
    /// one was on the disk yet. Otherwise the change is repeated, and the test tries once more.</summary>
    [Fact(Skip = "Switched off by NEXUS_IT_SKIP (crash)", SkipType = typeof(TestGroups), SkipUnless = nameof(TestGroups.Crash))]
    public async Task ChangeIsLostInTheCrash_AndItsTransactionIdIsUsedAgain_IsNotReportedAsSaved()
    {
        string connection = await DatabaseAsync();
        await using RunningServer server = await RunningServer.StartReadyAsync(connection, configure: RunningServer.WithoutBackgroundWork);
        Guid alice = await ChangesTests.AddUserAsync(server, "alice");
        await PostgresServer.ExecuteAsync(connection, "CREATE TABLE others (number int)");
        int saved = 0;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            await server.UntilAsync(() => server.Owner.Current is not null);
            string? status = null;
            Exception? problem = await Record.ExceptionAsync(() => server.Changes.RunAsync([alice], async change =>
            {
                long revision = await ChangesTests.RaiseRevisionAsync(change, alice);
                if (status is null)
                {
                    string lost = await change.Database.Database.SqlQuery<string>($"SELECT pg_current_xact_id()::text AS \"Value\"").SingleAsync();
                    await postgres.CrashAsync();
                    await PostgresServer.ExecuteAsync(connection, "INSERT INTO others VALUES (1)");
                    status = await PostgresServer.ReadAsync<string>(connection, $"SELECT pg_xact_status('{lost}'::xid8)");
                }

                return revision;
            }, Cancelled));

            if (status is "committed")
            {
                Assert.IsType<ChangeUncertainException>(problem);
                Assert.Equal(saved, await ChangesTests.RevisionAsync(connection));
                return;
            }

            Assert.Equal("aborted", status);
            if (problem is null)
            {
                saved++;
            }
            else
            {
                // The server had noticed the crash, so it did not own the database when it repeated the change.
                Assert.Equal(ChangeRefusal.NotOwner, Assert.IsType<ChangeRefusedException>(problem).Refusal);
            }
        }

        Assert.Fail("No ID was used again.");
    }

    [Fact(Skip = "Switched off by NEXUS_IT_SKIP (crash)", SkipType = typeof(TestGroups), SkipUnless = nameof(TestGroups.Crash))]
    public async Task CrashesUnderLoad_NothingIsLostOrDoneTwice()
    {
        string connection = await DatabaseAsync();
        await using Scene scene = await Scene.CreateAsync(connection, builder => builder.Configuration.AddInMemoryCollection(
            [new("Nexus:Calls:StartsPerMinute", "10000"), new("Nexus:Calls:ConnectingSeconds", "300"), new("Nexus:Accounts:EnrolmentsPerMinute", "1000")]));
        List<(Device, Device)> pairs = [];
        for (int pair = 0; pair < 6; pair++)
        {
            pairs.Add((await scene.SignInAsync($"caller{pair}"), await scene.SignInAsync($"recipient{pair}")));
        }

        using CancellationTokenSource enough = new();
        ConcurrentQueue<Guid> confirmed = [];
        Task working = Task.WhenAll(pairs.Select(pair => Persistence.CallAgainAndAgainAsync(pair.Item1, pair.Item2, confirmed, enough.Token)));
        for (int round = 0; round < 4; round++)
        {
            await Persistence.UntilMoreAsync(confirmed, working);
            await postgres.CrashAsync();
        }

        await Persistence.UntilMoreAsync(confirmed, working);
        await enough.CancelAsync();
        await working;
        await Persistence.AssertNothingLostAsync(connection, confirmed);
        Assert.Equal(HttpStatusCode.OK, await scene.Server.StatusAsync("/health/ready"));
    }

    /// <summary>With connections that are used again, and with commits that wait for the disk. Both are the
    /// normal case outside the tests.</summary>
    private async Task<string> DatabaseAsync()
    {
        NpgsqlConnectionStringBuilder connection = new(await postgres.CreateDatabaseAsync()) { Pooling = true };
        await PostgresServer.ExecuteAsync(connection.ConnectionString, $"ALTER DATABASE {connection.Database} SET synchronous_commit = on");
        NpgsqlConnection.ClearAllPools();
        await postgres.CheckpointAsync();
        return connection.ConnectionString;
    }
}
