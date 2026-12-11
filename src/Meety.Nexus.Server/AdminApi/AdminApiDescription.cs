using Meety.Nexus.Server.Hosting;
using Microsoft.OpenApi;

namespace Meety.Nexus.Server.AdminApi;

/// <summary><c>doc/api/admin-openapi-v1.json</c></summary>
internal static class AdminApiDescription
{
    public const string Name = "admin-v1";

    public static void AddAdminApiDescription(this IServiceCollection services) => services.AddApiDescription(
        Name,
        new OpenApiInfo
        {
            Title = "Meety Nexus Admin API",
            Version = "v1",
            Description = "For Nexus Admin. It exists only at the address of Nexus Admin. Every change needs an Origin header with exactly this address. "
                + $"A session goes on only with requests that carry the header {AdministratorSignIn.ByPersonHeader}; "
                + $"the header {AdministratorSignIn.SessionEndsHeader} in each answer says when it ends.",
        },
        "Administrator",
        new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Cookie,
            Name = AdministratorSignIn.CookieName,
            Description = "Set by signing in.",
        },
        Entrance.Admin,
        "admin/v1/");
}
