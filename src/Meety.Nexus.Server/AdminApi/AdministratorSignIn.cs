using System.Globalization;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Meety.Nexus.Server.Administration;
using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.AdminApi;

/// <summary>Whoever can open the local socket is the operator: the folder belongs to the server's
/// user alone.</summary>
public sealed class LocalOperatorSignIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "LocalOperator";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Context.Entrance() != Entrance.Local)
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        Context.Features.Set(Actor.CommandLine);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(Scheme.Name)), Scheme.Name)));
    }
}

/// <summary>Recognizes an administrator by the cookie of Nexus Admin, at the entrance for Nexus Admin only.</summary>
public sealed class AdministratorSignIn(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, AdminSessions sessions)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Administrator";

    /// <summary>The prefix makes browsers insist on this one host, HTTPS and no domain. Browsers do not
    /// separate cookies by port, so the communication client uses another name.</summary>
    public const string CookieName = "__Host-nexus-admin";

    /// <summary>The page sends it with a request that a person has caused. Others do not keep the session alive.</summary>
    public const string ByPersonHeader = "Nexus-By-Person";

    /// <summary>In every answer: when the session ends if nobody does anything.</summary>
    public const string SessionEndsHeader = "Nexus-Session-Ends";

    internal static void SignIn(HttpContext context, NewSession session)
    {
        context.Response.Cookies.Append(CookieName, session.Token, Cookie(null));
        WriteEnd(context.Response, session.Who);
    }

    internal static void SignOut(HttpResponse response)
    {
        response.Cookies.Append(CookieName, string.Empty, Cookie(TimeSpan.Zero));
        response.Headers.Remove(SessionEndsHeader);
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Context.Entrance() != Entrance.Admin || !Request.Cookies.TryGetValue(CookieName, out string? token)
            || await sessions.FindAsync(token, Request.Headers.ContainsKey(ByPersonHeader), Context.RequestAborted).ConfigureAwait(false) is not { } who)
        {
            return AuthenticateResult.NoResult();
        }

        Context.Features.Set(who);
        Context.Features.Set(who.Actor);
        WriteEnd(Response, who);
        ClaimsIdentity identity = new([new Claim(ClaimTypes.NameIdentifier, who.Actor.AdministratorId.ToString()!)], Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    private static void WriteEnd(HttpResponse response, SignedInAdministrator who) =>
        response.Headers[SessionEndsHeader] = who.EndsAt.ToString("O", CultureInfo.InvariantCulture);

    /// <summary>Without a lifetime it also ends with the browser.</summary>
    private static CookieOptions Cookie(TimeSpan? lifetime) => new()
    {
        Path = "/",
        Secure = true,
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        MaxAge = lifetime,
        IsEssential = true,
    };
}

internal static class AdminOriginCheck
{
    /// <summary>A change must come from the page of Nexus Admin. The address of the communication client is
    /// refused too, also on the same host.</summary>
    public static void UseAdminOriginCheck(this WebApplication app) => app.Use(async (context, next) =>
    {
        if (context.Entrance() == Entrance.Admin && !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        {
            string? own = context.RequestServices.GetRequiredService<AdminAddress>().Origin;
            if (own is null || context.Request.Headers.Origin != own)
            {
                await Problems.Create(StatusCodes.Status403Forbidden, Problems.ForeignOrigin, $"Changes are accepted from {own} only.")
                    .ExecuteAsync(context).ConfigureAwait(false);
                return;
            }
        }

        await next(context).ConfigureAwait(false);
    });
}
