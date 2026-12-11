using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(Meety.Nexus.IntegrationTests.PostgresServer))]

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
            return;
        }

        _container = new PostgreSqlBuilder(Image).Build();
        await _container.StartAsync();
        _admin = _container.GetConnectionString();
    }

    /// <summary>Creates an empty database and returns its connection string.</summary>
    public async Task<string> CreateDatabaseAsync()
    {
        string name = $"nexus_{Guid.NewGuid():N}";
        await ExecuteAsync(_admin, $"CREATE DATABASE {name}");
        return new NpgsqlConnectionStringBuilder(_admin) { Database = name, Pooling = false }.ConnectionString;
    }

    /// <summary>Kills one of PostgreSQL's processes, as a lack of memory would. PostgreSQL then ends all
    /// connections, forgets what was not written yet and recovers. Only for tests that run alone.</summary>
    /// <returns>When it answers again.</returns>
    public async Task CrashAsync()
    {
        try
        {
            await ExecuteAsync(_admin, "COPY (SELECT 1) TO PROGRAM 'kill -9 $PPID'");
        }
        catch (NpgsqlException)
        {
            // Nobody answers any more.
        }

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
