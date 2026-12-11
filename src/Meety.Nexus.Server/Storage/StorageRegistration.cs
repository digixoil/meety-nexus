using Meety.Nexus.Server.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Meety.Nexus.Server.Storage;

public static class StorageRegistration
{
    /// <summary>Under this name Npgsql writes traces and metrics: the text of a command, never its
    /// values.</summary>
    public const string TelemetryName = "Npgsql";

    private const int DefaultPoolSize = 20;

    public static IServiceCollection AddNexusStorage(this IServiceCollection services)
    {
        services.AddSingleton(provider =>
        {
            // The name replaces the connection string in traces and metrics.
            NpgsqlDataSourceBuilder builder = new(
                PooledConnectionString(provider.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString))
            { Name = "nexus" };
            return builder.Build();
        });
        services.AddDbContextFactory<NexusDbContext>((provider, options) =>
            options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>()));
        services.AddSingleton(new DatabaseOwnerTimes());
        services.AddSingleton<DatabaseOwner>();
        services.AddHostedService(provider => provider.GetRequiredService<DatabaseOwner>());
        services.AddSingleton<Changes>();
        return services;
    }

    /// <summary>Connections for requests and background work. The server side limits keep one stuck
    /// transaction from blocking others.</summary>
    internal static string PooledConnectionString(string configured)
    {
        NpgsqlConnectionStringBuilder builder = WithoutKerberos(configured);
        builder.ApplicationName = "meety-nexus";
        if (!builder.ContainsKey("Maximum Pool Size") || builder.MaxPoolSize == new NpgsqlConnectionStringBuilder().MaxPoolSize)
        {
            builder.MaxPoolSize = DefaultPoolSize;
        }

        builder.CommandTimeout = 10;
        builder.Timeout = 5;
        AddServerSettings(builder, "-c lock_timeout=3000 -c idle_in_transaction_session_timeout=10000");
        return builder.ConnectionString;
    }

    /// <summary>Named for the same reason as the other connections.</summary>
    internal static NpgsqlDataSource OwnerConnections(string configured) =>
        new NpgsqlDataSourceBuilder(OwnerConnectionString(configured)) { Name = "nexus-owner" }.Build();

    /// <summary>The driver tries Kerberos first, and the runtime writes an error if its library is missing, as
    /// in the container. Whoever uses Kerberos says so in the connection string.</summary>
    private static NpgsqlConnectionStringBuilder WithoutKerberos(string configured)
    {
        NpgsqlConnectionStringBuilder builder = new(configured);
        if (!builder.ShouldSerialize("GSS Encryption Mode"))
        {
            builder.GssEncryptionMode = GssEncryptionMode.Disable;
        }

        return builder;
    }

    /// <summary>The connection that holds the instance lock. PostgreSQL notices within about 25
    /// seconds when its other end has disappeared, and frees the lock.</summary>
    internal static string OwnerConnectionString(string configured)
    {
        NpgsqlConnectionStringBuilder builder = WithoutKerberos(configured);
        builder.ApplicationName = "meety-nexus-owner";
        builder.Pooling = false;
        builder.CommandTimeout = 5;
        builder.Timeout = 5;
        AddServerSettings(builder, "-c tcp_keepalives_idle=10 -c tcp_keepalives_interval=5 -c tcp_keepalives_count=3");
        return builder.ConnectionString;
    }

    private static void AddServerSettings(NpgsqlConnectionStringBuilder builder, string settings) =>
        builder.Options = string.IsNullOrWhiteSpace(builder.Options) ? settings : $"{builder.Options} {settings}";
}
