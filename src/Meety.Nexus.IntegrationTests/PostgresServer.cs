using Npgsql;
using Testcontainers.PostgreSql;
using Xunit.Sdk;
using Xunit.v3;

[assembly: AssemblyFixture(typeof(Meety.Nexus.IntegrationTests.PostgresServer))]

// Each test has a database and a server of its own. Otherwise the tests of one class wait for each other.
[assembly: Parallelization(Mode = ParallelMode.All)]

namespace Meety.Nexus.IntegrationTests;

/// <summary>A real PostgreSQL for all tests; each test gets a database of its own. Uses the server
/// named by NEXUS_IT_POSTGRES (CI service), otherwise starts the pinned image with Docker. Without
/// either the tests fail: most of what they check exists only with a real PostgreSQL.</summary>
public sealed class PostgresServer : IAsyncLifetime
{
    /// <summary>Keep equal to the CI service image.</summary>
    public const string Image = "postgres:18.7";

    private PostgreSqlContainer? _container;
    private string _admin = string.Empty;

    public async ValueTask InitializeAsync()
    {
        string? external = Environment.GetEnvironmentVariable("NEXUS_IT_POSTGRES");
        if (!string.IsNullOrWhiteSpace(external))
        {
            _admin = external;
            await WaitUntilReadyAsync();
        }
        else
        {
            _container = new PostgreSqlBuilder(Image)
                .WithCommand("-c", "max_connections=300") // Many servers at once, each with connections of its own.
                .Build();
            await _container.StartAsync();
            _admin = _container.GetConnectionString();
        }

        // Otherwise it writes each file of each database on its own when it recovers from a crash, which
        // takes long with the many databases of the tests.
        await ExecuteAsync(_admin, "ALTER SYSTEM SET recovery_init_sync_method = syncfs");
        await ExecuteAsync(_admin, "SELECT pg_reload_conf()");
    }

    /// <summary>Creates an empty database and returns its connection string.</summary>
    public async Task<string> CreateDatabaseAsync()
    {
        string name = $"nexus_{Guid.NewGuid():N}";
        await ExecuteAsync(_admin, $"CREATE DATABASE {name}");
        return new NpgsqlConnectionStringBuilder(_admin) { Database = name, Pooling = false }.ConnectionString;
    }

    /// <summary>Writes everything to the disk, so that a crash afterwards replays only what follows. Each
    /// database of the earlier tests stays in the write-ahead log until the next checkpoint (several hundred
    /// MB), and replaying that can take longer than the tests wait on a slow disk. Call it before the test's
    /// own work: a checkpoint in a transaction also saves which transaction IDs are used.</summary>
    public Task CheckpointAsync() => ExecuteAsync(_admin, "CHECKPOINT");

    /// <summary>Kills one of PostgreSQL's processes, as a lack of memory would. PostgreSQL then ends all
    /// connections, forgets what was not written yet and recovers. Only for tests that run alone.</summary>
    /// <returns>When it answers again. With real writes to a disk that can take many seconds.</returns>
    public async Task CrashAsync()
    {
        // PostgreSQL may accept connections for a moment until it notices. This one shows that it has.
        await using NpgsqlConnection witness = new(new NpgsqlConnectionStringBuilder(_admin) { Pooling = false }.ConnectionString);
        await witness.OpenAsync();

        try
        {
            await ExecuteAsync(_admin, "COPY (SELECT 1) TO PROGRAM 'kill -9 $PPID'");
        }
        catch (NpgsqlException)
        {
            // Nobody answers any more.
        }

        await using NpgsqlCommand wait = new("SELECT pg_sleep(60)", witness) { CommandTimeout = 70 };
        await Assert.ThrowsAnyAsync<NpgsqlException>(() => wait.ExecuteNonQueryAsync());
        await WaitUntilReadyAsync();
    }

    public static async Task<int> ExecuteAsync(string connectionString, string sql)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = new(sql, connection);
        return await command.ExecuteNonQueryAsync();
    }

    public static async Task<T> ReadAsync<T>(string connectionString, string sql)
    {
        await using NpgsqlConnection connection = new(connectionString);
        await connection.OpenAsync();
        await using NpgsqlCommand command = new(sql, connection);
        return (T)(await command.ExecuteScalarAsync())!;
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    private async Task WaitUntilReadyAsync()
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                await ExecuteAsync(_admin, "SELECT 1");
                return;
            }
            catch (NpgsqlException) when (attempt < 600)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100));
            }
        }
    }
}
