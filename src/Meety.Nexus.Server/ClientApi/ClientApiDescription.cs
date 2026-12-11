using Meety.Nexus.Server.Hosting;
using Microsoft.OpenApi;

namespace Meety.Nexus.Server.ClientApi;

/// <summary><c>doc/api/client-openapi-v1.json</c></summary>
internal static class ClientApiDescription
{
    public const string Name = "client-v1";

    public static void AddClientApiDescription(this IServiceCollection services) => services.AddApiDescription(
        Name,
        new OpenApiInfo
        {
            Title = "Meety Nexus Client API",
            Version = "v1",
            Description = "For programs that make and receive calls. States, events and the rules for clients are in doc/architecture.md. "
                + "Fields and problem types can be added at any time, so ignore what you do not know.",
        },
        "Device",
        new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            Description = "The token of the device, from signing in. A browser has it in a cookie instead and must send an Origin header with every change.",
        },
        Entrance.Client,
        "api/v1/");
}
