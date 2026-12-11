namespace Meety.Nexus.Server.Hosting;

/// <summary>Opens the entrances of the server.</summary>
internal static class Listening
{
    public const int DefaultPort = 8090;

    /// <summary>The port for clients follows the framework's own settings. The local socket is always added,
    /// the port for Nexus Admin only if it is switched on. Each connection is marked with its entrance when it
    /// is accepted.</summary>
    public static void AddEntrances(this WebApplicationBuilder builder)
    {
        AdminOptions admin = builder.Configuration.GetSection(AdminOptions.SectionName).Get<AdminOptions>() ?? new AdminOptions();
        int? adminPort = admin.Port();
        List<string> addresses = [ForClients(builder)];
        if (Path.IsPathFullyQualified(admin.SocketPath)) // Otherwise the validation refuses it with a message.
        {
            addresses.Add($"http://unix:{(admin.SocketPath.StartsWith('/') ? admin.SocketPath : "/" + admin.SocketPath)}");
        }

        if (adminPort is not null)
        {
            addresses.Add(admin.ListenUrl);
        }

        builder.WebHost.UseUrls(string.Join(';', addresses));
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.ConfigureEndpointDefaults(listen =>
        {
            EntranceMetadata mark = new(
                listen.SocketPath is not null ? Entrance.Local
                : listen.IPEndPoint?.Port == adminPort ? Entrance.Admin
                : Entrance.Client);
            listen.Use(next => connection =>
            {
                connection.Features.Set(mark);
                return next(connection);
            });
        }));
    }

    private static string ForClients(WebApplicationBuilder builder)
    {
        string? addresses = builder.WebHost.GetSetting(WebHostDefaults.ServerUrlsKey);
        if (!string.IsNullOrWhiteSpace(addresses))
        {
            return addresses;
        }

        string? ports = builder.WebHost.GetSetting(WebHostDefaults.HttpPortsKey);
        return string.IsNullOrWhiteSpace(ports)
            ? $"http://127.0.0.1:{DefaultPort}"
            : string.Join(';', ports.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(port => $"http://*:{port}"));
    }
}
