using Meety.Nexus.Server.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Meety.Nexus.Server.Storage;

public static class StorageRegistration
{
    private const int DefaultPoolSize = 20;

    public static IServiceCollection AddNexusStorage(this IServiceCollection services)
    {
        services.AddSingleton(provider => NpgsqlDataSource.Create(
            PooledConnectionString(provider.GetRequiredService<IOptions<DatabaseOptions>>().Value.ConnectionString)));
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
        NpgsqlConnectionStringBuilder builder = new(configured) { ApplicationName = "meety-nexus" };
        if (!builder.ContainsKey("Maximum Pool Size") || builder.MaxPoolSize == new NpgsqlConnectionStringBuilder().MaxPoolSize)
        {
            builder.MaxPoolSize = DefaultPoolSize;
        }

        builder.CommandTimeout = 10;
        builder.Timeout = 5;
        AddServerSettings(builder, "-c lock_timeout=3000 -c idle_in_transaction_session_timeout=10000");
        return builder.ConnectionString;
    }

    /// <summary>The connection that holds the instance lock. PostgreSQL notices within about 25
    /// seconds when its other end has disappeared, and frees the lock.</summary>
    internal static string OwnerConnectionString(string configured)
    {
        NpgsqlConnectionStringBuilder builder = new(configured)
        {
            ApplicationName = "meety-nexus-owner",
            Pooling = false,
            CommandTimeout = 5,
            Timeout = 5,
        };
        AddServerSettings(builder, "-c tcp_keepalives_idle=10 -c tcp_keepalives_interval=5 -c tcp_keepalives_count=3");
        return builder.ConnectionString;
    }

    private static void AddServerSettings(NpgsqlConnectionStringBuilder builder, string settings) =>
        builder.Options = string.IsNullOrWhiteSpace(builder.Options) ? settings : $"{builder.Options} {settings}";
}
