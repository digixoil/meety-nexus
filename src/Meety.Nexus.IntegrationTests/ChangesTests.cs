using Meety.Nexus.Server.Storage;
using Microsoft.EntityFrameworkCore;

namespace Meety.Nexus.IntegrationTests;

/// <summary>One change at a time: order, deadlocks, broken connections and commits.</summary>
public sealed class ChangesTests(PostgresServer postgres)
{
    private static CancellationToken Cancelled => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RunAsync_SameUser_WaitsAndTakesTheTimeAfterwards()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await RunningServer.StartReadyAsync(connection);
        Guid alice = await AddUserAsync(server, "alice");
        TaskCompletionSource firstHasLock = new();
        TaskCompletionSource release = new();
        DateTimeOffset released = default;

        Task<long> first = server.Changes.RunAsync([alice], async change =>
        {
            firstHasLock.TrySetResult();
            await release.Task;
            return await RaiseRevisionAsync(change, alice);
        }, Cancelled);
        await firstHasLock.Task;
        Task<(long Revision, DateTimeOffset Now)> second = server.Changes.RunAsync(
            [alice], async change => (await RaiseRevisionAsync(change, alice), change.Now), Cancelled);
        await Task.Delay(300, Cancelled);
        Assert.False(second.IsCompleted);
        released = DateTimeOffset.UtcNow;
        release.SetResult();

        Assert.Equal(1, await first);
        (long revision, DateTimeOffset now) = await second;
        Assert.Equal(2, revision);
        Assert.True(now >= released.AddMilliseconds(-1), "The time was taken before the lock.");
    }

    [Fact]
    public async Task RunAsync_ManyPairsInAnyOrder_NoDeadlockAndNothingLost()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await RunningServer.StartReadyAsync(connection);
        Guid[] users = [await AddUserAsync(server, "a"), await AddUserAsync(server, "b"), await AddUserAsync(server, "c")];
        const int Rounds = 120;

        await Parallel.ForEachAsync(Enumerable.Range(0, Rounds), new ParallelOptions { MaxDegreeOfParallelism = 12, CancellationToken = Cancelled }, async (round, _) =>
        {
            Guid one = users[round % 3];
            Guid other = users[(round + 1 + (round % 2)) % 3];
            Guid[] order = round % 4 < 2 ? [one, other] : [other, one];
            await server.Changes.RunAsync(order, async change =>
            {
                await RaiseRevisionAsync(change, order[0]);
                return await RaiseRevisionAsync(change, order[1]);
            }, Cancelled);
        });

        Assert.Equal(Rounds * 2, await PostgresServer.ReadAsync<decimal>(connection, "SELECT sum(revision) FROM users"));
        Assert.Equal(0, await PostgresServer.ReadAsync<long>(connection, "SELECT deadlocks FROM pg_stat_database WHERE datname = current_database()"));
    }

    [Fact]
    public async Task RunAsync_AnotherUserTurnsOutToBeInvolved_BeginsAgainWithBoth()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await RunningServer.StartReadyAsync(connection);
        Guid alice = await AddUserAsync(server, "alice");
        Guid bob = await AddUserAsync(server, "bob");
        int runs = 0;

        await server.Changes.RunAsync([bob], async change =>
        {
            runs++;
            await RaiseRevisionAsync(change, bob);
            change.RequireLocked(alice);
            return await RaiseRevisionAsync(change, alice);
        }, Cancelled);

        Assert.Equal(2, runs);
        Assert.Equal(2, await PostgresServer.ReadAsync<decimal>(connection, "SELECT sum(revision) FROM users"));
    }

    [Fact]
    public async Task RunAsync_LockHeldForTooLong_IsRefusedAsBusy()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await RunningServer.StartReadyAsync(connection);
        Guid alice = await AddUserAsync(server, "alice");
        TaskCompletionSource hasLock = new();
        TaskCompletionSource release = new();
        Task<int> holder = server.Changes.RunAsync([alice], async _ =>
        {
            hasLock.TrySetResult();
            await release.Task;
            return 0;
        }, Cancelled);
        await hasLock.Task;

        ChangeRefusedException refused = await Assert.ThrowsAsync<ChangeRefusedException>(
            () => server.Changes.RunAsync([alice], change => RaiseRevisionAsync(change, alice), Cancelled));

        Assert.Equal(ChangeRefusal.Busy, refused.Refusal);
        release.SetResult();
        await holder;
    }

    [Fact]
    public async Task RunAsync_WorkFails_SavesNothing()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await RunningServer.StartReadyAsync(connection);
        Guid alice = await AddUserAsync(server, "alice");

        await Assert.ThrowsAsync<InvalidOperationException>(() => server.Changes.RunAsync<int>([alice], async change =>
        {
            await RaiseRevisionAsync(change, alice);
            throw new InvalidOperationException("no");
        }, Cancelled));

        Assert.Equal(0, await RevisionAsync(connection));
    }

    [Fact]
    public async Task RunAsync_CallerGoesAwayMeanwhile_IsSavedAllTheSame()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await RunningServer.StartReadyAsync(connection);
        Guid alice = await AddUserAsync(server, "alice");
        using CancellationTokenSource caller = new();

        await server.Changes.RunAsync([alice], async change =>
        {
            await caller.CancelAsync();
            return await RaiseRevisionAsync(change, alice);
        }, caller.Token);

        Assert.Equal(1, await RevisionAsync(connection));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => server.Changes.RunAsync([alice], change => RaiseRevisionAsync(change, alice), caller.Token));
        Assert.Equal(1, await RevisionAsync(connection));
    }

    [Fact]
    public async Task RunAsync_CallerGoesAwayBeforeItBeginsAgain_IsSavedAllTheSame()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await RunningServer.StartReadyAsync(connection);
        Guid alice = await AddUserAsync(server, "alice");
        Guid bob = await AddUserAsync(server, "bob");
        using CancellationTokenSource caller = new();

        await server.Changes.RunAsync([bob], async change =>
        {
            await caller.CancelAsync();
            change.RequireLocked(alice);
            return await RaiseRevisionAsync(change, alice);
        }, caller.Token);

        Assert.Equal(1, await PostgresServer.ReadAsync<decimal>(connection, "SELECT sum(revision) FROM users"));
    }

    [Fact]
    public async Task RunAsync_ConnectionBreaksBeforeTheCommit_IsRepeatedOnce()
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using RunningServer server = await RunningServer.StartReadyAsync(connection);
        Guid alice = await AddUserAsync(server, "alice");
        int runs = 0;

        await server.Changes.RunAsync([alice], async change =>
        {
            if (++runs == 1)
            {
                int process = await change.Database.Database.SqlQuery<int>($"SELECT pg_backend_pid() AS \"Value\"").SingleAsync();
                await PostgresServer.ExecuteAsync(connection, $"SELECT pg_terminate_backend({process})");
            }

            return await RaiseRevisionAsync(change, alice);
        }, Cancelled);

        Assert.Equal(2, runs);
        Assert.Equal(1, await RevisionAsync(connection));
    }

    [Theory]
    [InlineData(Cut.BeforeCommit, 2)]
    [InlineData(Cut.AfterCommit, 1)]
    public async Task RunAsync_ConnectionBreaksDuringTheCommit_TakesEffectExactlyOnce(Cut cut, int expectedRuns)
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using CuttingProxy proxy = new(connection);
        await using RunningServer server = await RunningServer.StartReadyAsync(proxy.ConnectionString, configure: RunningServer.WithoutBackgroundWork);
        Guid alice = await AddUserAsync(server, "alice");
        int runs = 0;
        proxy.AtNextCommit(cut);

        long revision = await server.Changes.RunAsync([alice], change =>
        {
            runs++;
            return RaiseRevisionAsync(change, alice);
        }, Cancelled);

        Assert.Equal(1, proxy.Cuts);
        Assert.Equal(expectedRuns, runs);
        Assert.Equal(1, revision);
        Assert.Equal(1, await RevisionAsync(connection));
    }

    [Theory]
    [InlineData(Cut.BeforeCommit, 0)]
    [InlineData(Cut.AfterCommit, 1)]
    public async Task RunAsync_DatabaseCannotBeAskedAfterwards_SaysThatTheResultIsUnknown(Cut cut, long saved)
    {
        string connection = await postgres.CreateDatabaseAsync();
        await using CuttingProxy proxy = new(connection);
        await using RunningServer server = await RunningServer.StartReadyAsync(proxy.ConnectionString, configure: RunningServer.WithoutBackgroundWork);
        Guid alice = await AddUserAsync(server, "alice");
        int runs = 0;
        proxy.AtNextCommit(cut, refuseAfterwards: true);

        await Assert.ThrowsAsync<ChangeUncertainException>(() => server.Changes.RunAsync([alice], change =>
        {
            runs++;
            return RaiseRevisionAsync(change, alice);
        }, Cancelled));

        Assert.Equal(1, runs);
        Assert.Equal(saved, await RevisionAsync(connection));
    }

    internal static async Task<Guid> AddUserAsync(RunningServer server, string name)
    {
        Guid id = Guid.CreateVersion7();
        await server.Changes.RunAsync([], change =>
        {
            change.Database.Users.Add(new User { Id = id, LoginName = name, LoginKey = name, DisplayName = name, CreatedAt = change.Now });
            return Task.FromResult(0);
        }, Cancelled);
        return id;
    }

    internal static async Task<long> RaiseRevisionAsync(Change change, Guid id)
    {
        User user = await change.Database.Users.SingleAsync(row => row.Id == id);
        user.Revision++;
        await change.Database.SaveChangesAsync();
        return user.Revision;
    }

    internal static Task<long> RevisionAsync(string connection) => PostgresServer.ReadAsync<long>(connection, "SELECT revision FROM users");
}
