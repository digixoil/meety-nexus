using Microsoft.AspNetCore.Authorization;

namespace Meety.Nexus.Server.Hosting;

/// <summary>Where a connection came in. Nothing in a request can change that.</summary>
[Flags]
public enum Entrance
{
    None = 0,

    /// <summary>The port for communication clients.</summary>
    Client = 1,

    /// <summary>The socket for commands on this machine.</summary>
    Local = 2,

    /// <summary>The port for Nexus Admin.</summary>
    Admin = 4,
}

public sealed record EntranceMetadata(Entrance Entrance);

public static class Entrances
{
    /// <summary>Everything for operators is below this path.</summary>
    public const string AdministrationPath = "/admin";

    /// <summary>Says at which entrance an endpoint exists.</summary>
    public static TBuilder At<TBuilder>(this TBuilder endpoint, Entrance entrance)
        where TBuilder : IEndpointConventionBuilder =>
        endpoint.WithMetadata(new EntranceMetadata(entrance));

    public static Entrance Entrance(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Features.Get<EntranceMetadata>()?.Entrance ?? Hosting.Entrance.None;
    }

    /// <summary>An endpoint exists only at its own entrance. One that does not say where it exists, or
    /// who may use it, exists nowhere: a forgotten rule closes instead of opening.</summary>
    internal static void UseEntrances(this WebApplication app) => app.Use((context, next) =>
    {
        bool exists = context.GetEndpoint() switch
        {
            RouteEndpoint endpoint => IsHere(endpoint, context.Entrance()) && SaysWhoMayUseIt(endpoint),

            // Routing's own answer to a wrong method or content type. It must not tell what exists at
            // the other entrances.
            not null => context.Entrance() == Hosting.Entrance.Local
                || context.Request.Path.StartsWithSegments(AdministrationPath) == (context.Entrance() == Hosting.Entrance.Admin),
            null => true,
        };
        if (!exists)
        {
            context.SetEndpoint(null);
        }

        return next(context);
    });

    private static bool IsHere(Endpoint endpoint, Entrance entrance) =>
        endpoint.Metadata.GetMetadata<EntranceMetadata>() is { } exists && (exists.Entrance & entrance) != Hosting.Entrance.None;

    private static bool SaysWhoMayUseIt(Endpoint endpoint) =>
        endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null
        || endpoint.Metadata.GetMetadata<IAuthorizeData>() is not null
        || endpoint.Metadata.GetMetadata<AuthorizationPolicy>() is not null;
}
