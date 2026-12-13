using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Security.Authentication;
using Meety.Nexus.Server.Diagnostics;
using Meety.Nexus.Server.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Meety.Nexus.Server.Storage;

/// <summary>The right to change the database, from taking it until losing it.</summary>
[SuppressMessage("Design", "CA1001", Justification = "A token source without a timer holds nothing that needs disposing, and tokens may outlive the ownership.")]
public sealed class Ownership
{
    private readonly CancellationTokenSource _lost = new();
    private readonly ConcurrentQueue<TaskCompletionSource> _questions = [];

    internal Ownership(Guid id, DateTimeOffset since)
    {
        Id = id;
        Since = since;
        Lost = _lost.Token;
    }

    /// <summary>The value in the <c>instance</c> table.</summary>
    public Guid Id { get; }

    /// <summary>When this server took over. Older temporary data comes from before this start.</summary>
    public DateTimeOffset Since { get; }

    /// <summary>Fires when the ownership ends. Everything that works with the database on its own,
    /// and every event stream, stops then.</summary>
    public CancellationToken Lost { get; }

    internal Task EndAsync() => _lost.CancelAsync();

    /// <summary>Is done when a check that begins after this has succeeded.</summary>
    internal Task NextCheckAsync()
    {
        TaskCompletionSource question = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _questions.Enqueue(question);
        return question.Task.WaitAsync(Lost);
    }

    internal TaskCompletionSource[] TakeQuestions()
    {
        List<TaskCompletionSource> questions = [];
        while (_questions.TryDequeue(out TaskCompletionSource? question))
        {
            questions.Add(question);
        }

        return [.. questions];
    }
}

/// <summary>Waiting times; tests shorten them.</summary>
public sealed record DatabaseOwnerTimes
{
    public TimeSpan DatabaseAtStart { get; init; } = TimeSpan.FromMinutes(1);
    public TimeSpan OtherInstance { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan Check { get; init; } = TimeSpan.FromSeconds(5);
    public TimeSpan Retry { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan AskForResult { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>
/// Makes sure that only one server changes the database. Two things work together:
/// <list type="bullet">
/// <item>An advisory lock on a connection of its own keeps a second server waiting, and then out.
/// PostgreSQL frees it when the connection ends.</item>
/// <item>The row in <c>instance</c> names the owner. Whoever gets the lock writes a new ID there, and
/// every change compares it (<see cref="Changes"/>). A server that has lost the lock without noticing
/// can therefore not change anything once another has taken over.</item>
/// </list>
/// </summary>
public sealed partial class DatabaseOwner(
    IOptions<DatabaseOptions> options,
    IDbContextFactory<NexusDbContext> contexts,
    DatabaseOwnerTimes times,
    ServerExit exit,
    TimeProvider time,
    ILogger<DatabaseOwner> logger) : BackgroundService
{
    /// <summary>Any fixed number; advisory locks belong to one database.</summary>
    internal const long LockKey = 0x4E_45_58_55_53; // "NEXUS"

    private readonly SemaphoreSlim _checkNow = new(0, 1);
    private readonly Lazy<NpgsqlDataSource> _connections = new(() => StorageRegistration.OwnerConnections(options.Value.ConnectionString));
    private Ownership? _current;

    /// <summary><c>null</c> while this server may not change the database.</summary>
    public Ownership? Current => Volatile.Read(ref _current);

    /// <summary>A change found another owner: look at once instead of at the next check.</summary>
    internal void Doubt(Ownership ownership)
    {
        if (ReferenceEquals(ownership, Current))
        {
            CheckNow();
        }
    }

    /// <summary>Whether PostgreSQL has run without a break since this ownership began. It ends all
    /// connections when it stops or crashes.</summary>
    internal async Task<bool> IsStillConnectedAsync(Ownership ownership)
    {
        try
        {
            Task check = ownership.NextCheckAsync();
            CheckNow();
            await check.ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>The <c>migrate</c> command. Needs the lock, so no server may be running.</summary>
    public async Task<int> MigrateAsync(CancellationToken cancellationToken)
    {
        try
        {
            NpgsqlConnection connection = await ConnectAsync(Deadline(times.DatabaseAtStart), cancellationToken).ConfigureAwait(false);
            await using (connection.ConfigureAwait(false))
            {
                await LockAsync(connection, cancellationToken).ConfigureAwait(false);
                await FitSchemaAsync(migrate: true, cancellationToken).ConfigureAwait(false);
                return ExitCodes.Stopped;
            }
        }
        catch (CannotOwnException refused)
        {
            return refused.ExitCode;
        }
        catch (Exception exception) when (IsDatabaseProblem(exception))
        {
            DatabaseUnusable(logger, exception);
            return ExitCodes.DatabaseUnavailable;
        }
    }

    public override void Dispose()
    {
        _checkNow.Dispose();
        if (_connections.IsValueCreated)
        {
            _connections.Value.Dispose();
        }

        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            NpgsqlConnection? connection = await StartAsOwnerAsync(stoppingToken).ConfigureAwait(false);
            while (true)
            {
                await HoldAsync(connection, stoppingToken).ConfigureAwait(false);
                connection = await RegainAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (CannotOwnException refused)
        {
            exit.Stop(refused.ExitCode);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping. HoldAsync has given up the ownership.
        }
#pragma warning disable CA1031 // Without this service nothing may go on, whatever the reason.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Failed(logger, exception);
            exit.Stop(ExitCodes.Unexpected);
        }
    }

    private async Task<NpgsqlConnection> StartAsOwnerAsync(CancellationToken cancellationToken)
    {
        using Activity? trace = Traces.Source.StartActivity("nexus.database.start");
        long deadline = Deadline(times.DatabaseAtStart);
        while (true)
        {
            NpgsqlConnection connection = await ConnectAsync(deadline, cancellationToken).ConfigureAwait(false);
            try
            {
                await LockAsync(connection, cancellationToken).ConfigureAwait(false);
                await FitSchemaAsync(options.Value.MigrateAtStart, cancellationToken).ConfigureAwait(false);
                await TakeOverAsync(connection, Guid.NewGuid(), cancellationToken).ConfigureAwait(false);
                return connection;
            }
            catch (Exception exception) when (IsAway(exception) && Stopwatch.GetTimestamp() < deadline)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                DatabaseAway(logger, exception.Message);
                await Task.Delay(times.Retry, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsDatabaseProblem(exception))
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                DatabaseUnusable(logger, exception);
                throw new CannotOwnException(ExitCodes.DatabaseUnavailable);
            }
            catch
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
    }

    /// <summary>Returns when the ownership has been lost.</summary>
    private async Task HoldAsync(NpgsqlConnection connection, CancellationToken stoppingToken)
    {
        Ownership ownership = Current ?? throw new InvalidOperationException("Nothing to hold.");
        try
        {
            while (true)
            {
                await _checkNow.WaitAsync(times.Check, stoppingToken).ConfigureAwait(false);
                TaskCompletionSource[] questions = ownership.TakeQuestions();
                if (await ReadOwnerAsync(connection, CancellationToken.None).ConfigureAwait(false) != ownership.Id)
                {
                    OwnerChanged(logger);
                    return;
                }

                foreach (TaskCompletionSource question in questions)
                {
                    question.SetResult();
                }
            }
        }
        catch (NpgsqlException exception)
        {
            OwnershipLost(logger, exception.Message);
        }
        finally
        {
            // In this order: nothing new begins, what runs is told to stop, then others may take over.
            Volatile.Write(ref _current, null);
            await ownership.EndAsync().ConfigureAwait(false);
            await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>After a loss: waits as long as the database is away, but stops if another server
    /// has taken over. Tables are not updated here, because somebody may be restoring a backup.</summary>
    private async Task<NpgsqlConnection> RegainAsync(CancellationToken cancellationToken)
    {
        Guid id = Guid.NewGuid();
        string? lastProblem = null;
        while (true)
        {
            NpgsqlConnection connection = _connections.Value.CreateConnection();
            try
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                await LockAsync(connection, cancellationToken).ConfigureAwait(false);
                if (await SchemaFitsAsync(cancellationToken).ConfigureAwait(false))
                {
                    await TakeOverAsync(connection, id, cancellationToken).ConfigureAwait(false);
                    return connection;
                }

                Report("The tables do not fit this version; restart the server to update them.");
            }
            catch (Exception exception) when (IsDatabaseProblem(exception))
            {
                Report(exception.Message);
            }
            catch
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            await connection.DisposeAsync().ConfigureAwait(false);
            await Task.Delay(times.Retry, cancellationToken).ConfigureAwait(false);
        }

        void Report(string problem)
        {
            if (problem != lastProblem)
            {
                DatabaseAway(logger, problem);
                lastProblem = problem;
            }
        }
    }

    private async Task<NpgsqlConnection> ConnectAsync(long deadline, CancellationToken cancellationToken)
    {
        string? lastProblem = null;
        while (true)
        {
            NpgsqlConnection connection = _connections.Value.CreateConnection();
            try
            {
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                return connection;
            }
            catch (NpgsqlException exception)
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                if (Stopwatch.GetTimestamp() >= deadline || IsRefusedForGood(exception))
                {
                    DatabaseUnusable(logger, exception);
                    throw new CannotOwnException(ExitCodes.DatabaseUnavailable);
                }

                if (exception.Message != lastProblem)
                {
                    DatabaseAway(logger, exception.Message);
                    lastProblem = exception.Message;
                }
            }
            catch
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            await Task.Delay(times.Retry, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task LockAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        long deadline = Deadline(times.OtherInstance);
        bool reported = false;
        while (true)
        {
            NpgsqlCommand command = new("SELECT pg_try_advisory_lock($1)", connection);
            await using (command.ConfigureAwait(false))
            {
                command.Parameters.Add(new NpgsqlParameter<long> { TypedValue = LockKey });
                if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is true)
                {
                    return;
                }
            }

            if (Stopwatch.GetTimestamp() >= deadline)
            {
                AnotherInstance(logger);
                throw new CannotOwnException(ExitCodes.AnotherInstance);
            }

            if (!reported)
            {
                WaitingForInstance(logger, times.OtherInstance.TotalSeconds);
                reported = true;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task TakeOverAsync(NpgsqlConnection connection, Guid id, CancellationToken cancellationToken)
    {
        DateTimeOffset since = time.GetUtcNow().ToStoredPrecision();
        NpgsqlCommand command = new(
            "INSERT INTO instance (id, owner, since) VALUES (1, $1, $2) ON CONFLICT (id) DO UPDATE SET owner = $1, since = $2",
            connection);
        await using (command.ConfigureAwait(false))
        {
            // Waits for changes of the previous owner that are still running.
            command.CommandTimeout = 30;
            command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = id });
            command.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = since });
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        Volatile.Write(ref _current, new Ownership(id, since));
        TookOver(logger);
    }

    private static async Task<Guid?> ReadOwnerAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        NpgsqlCommand command = new("SELECT owner FROM instance WHERE id = 1", connection);
        await using (command.ConfigureAwait(false))
        {
            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
        }
    }

    private async Task FitSchemaAsync(bool migrate, CancellationToken cancellationToken)
    {
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            string[] applied = [.. await database.Database.GetAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false)];
            string[] known = [.. database.Database.GetMigrations()];
            if (applied.Except(known).Any())
            {
                SchemaTooNew(logger);
                throw new CannotOwnException(ExitCodes.SchemaMismatch);
            }

            int pending = known.Except(applied).Count();
            if (pending == 0)
            {
                return;
            }

            if (!migrate)
            {
                SchemaTooOld(logger, pending);
                throw new CannotOwnException(ExitCodes.SchemaMismatch);
            }

            Migrating(logger, pending);
            database.Database.SetCommandTimeout(TimeSpan.FromMinutes(10));
            await database.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<bool> SchemaFitsAsync(CancellationToken cancellationToken)
    {
        NexusDbContext database = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (database.ConfigureAwait(false))
        {
            IEnumerable<string> applied = await database.Database.GetAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false);
            return applied.ToHashSet(StringComparer.Ordinal).SetEquals(database.Database.GetMigrations());
        }
    }

    private void CheckNow()
    {
        try
        {
            _checkNow.Release();
        }
        catch (SemaphoreFullException)
        {
            // A check is already requested.
        }
    }

    private static bool IsDatabaseProblem(Exception exception) =>
        exception is NpgsqlException || DatabaseFailures.Classify(exception) is not DatabaseFailure.None;

    /// <summary>
    /// The database server answered, but the encrypted connection failed: its certificate was refused
    /// (another name, an unknown issuer, expired) or no common protocol exists. Trying again cannot
    /// help, so the server stops at once instead of waiting for the database.
    /// </summary>
    internal static bool IsRefusedForGood(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is AuthenticationException)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAway(Exception exception) =>
        DatabaseFailures.Classify(exception) is DatabaseFailure.ConnectionLost or DatabaseFailure.Timeout;

    private static long Deadline(TimeSpan wait) => Stopwatch.GetTimestamp() + (long)(wait.TotalSeconds * Stopwatch.Frequency);

    private sealed class CannotOwnException(int exitCode) : Exception("This server cannot own the database.")
    {
        public int ExitCode { get; } = exitCode;
    }

    [LoggerMessage(EventId = 1200, Level = LogLevel.Information, Message = "The database is ready and belongs to this server")]
    private static partial void TookOver(ILogger logger);

    [LoggerMessage(EventId = 1201, Level = LogLevel.Warning, Message = "Waiting for the database: {Problem}")]
    private static partial void DatabaseAway(ILogger logger, string problem);

    [LoggerMessage(EventId = 1202, Level = LogLevel.Critical, Message = "The database cannot be used; stopping")]
    private static partial void DatabaseUnusable(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 1203, Level = LogLevel.Warning, Message = "Another server uses this database; waiting up to {Seconds} seconds for it to stop")]
    private static partial void WaitingForInstance(ILogger logger, double seconds);

    [LoggerMessage(EventId = 1204, Level = LogLevel.Critical, Message = "Another server uses this database. Only one can run at a time; stopping")]
    private static partial void AnotherInstance(ILogger logger);

    [LoggerMessage(EventId = 1205, Level = LogLevel.Warning, Message = "Lost the connection that proves ownership of the database; nothing is changed until it is back: {Problem}")]
    private static partial void OwnershipLost(ILogger logger, string problem);

    [LoggerMessage(EventId = 1206, Level = LogLevel.Warning, Message = "The database names another owner, for example after a restore; nothing is changed until it is taken over again")]
    private static partial void OwnerChanged(ILogger logger);

    [LoggerMessage(EventId = 1207, Level = LogLevel.Information, Message = "Updating the tables ({Count} steps)")]
    private static partial void Migrating(ILogger logger, int count);

    [LoggerMessage(EventId = 1208, Level = LogLevel.Critical, Message = "The tables come from a newer version of Meety Nexus; stopping")]
    private static partial void SchemaTooNew(ILogger logger);

    [LoggerMessage(EventId = 1209, Level = LogLevel.Critical, Message = "The tables are {Count} steps behind and updating at the start is off. Run the migrate command; stopping")]
    private static partial void SchemaTooOld(ILogger logger, int count);

    [LoggerMessage(EventId = 1210, Level = LogLevel.Critical, Message = "Unexpected error while holding the database; stopping")]
    private static partial void Failed(ILogger logger, Exception exception);
}
