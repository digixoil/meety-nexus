using System.Security.Claims;
using System.Text.Encodings.Web;
using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.AdminApi;

/// <summary>Whoever can open the local socket is the operator: the folder belongs to the server's
/// user alone.</summary>
public sealed class LocalOperatorSignIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "LocalOperator";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(
        Context.Entrance() == Entrance.Local
            ? AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(Scheme.Name)), Scheme.Name))
            : AuthenticateResult.NoResult());
}

public static class AdminEndpoints
{
    internal static void MapAdminEndpoints(this WebApplication app)
    {
        RouteGroupBuilder api = app.MapGroup(Entrances.AdministrationPath + "/v1")
            .At(Entrance.Local)
            .RequireAuthorization(new AuthorizationPolicyBuilder(LocalOperatorSignIn.SchemeName).RequireAuthenticatedUser().Build());
        api.MapUserEndpoints();
    }
}
