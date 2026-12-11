using System.Security.Claims;
using System.Text.Encodings.Web;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.ClientApi;

/// <summary>Recognizes a device by its token: from the <c>Authorization</c> header, or from the cookie
/// of a browser. If there is a header, the cookie does not count.</summary>
public sealed class DeviceSignIn(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, AccountService accounts, DeviceContacts contacts)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Device";

    /// <summary>The prefix makes browsers insist on this one host, HTTPS and no domain. Browsers do
    /// not separate cookies by port, so other applications of Nexus use other names.</summary>
    public const string CookieName = "__Host-nexus-device";

    private const string Bearer = "Bearer ";

    /// <summary>Longest time browsers accept. It starts anew whenever the client is opened.</summary>
    private static readonly TimeSpan CookieLifetime = TimeSpan.FromDays(400);

    internal static bool UsesCookie(HttpRequest request) =>
        request.Headers.Authorization.Count == 0 && request.Cookies.ContainsKey(CookieName);

    internal static void WriteCookie(HttpResponse response, string token) =>
        response.Cookies.Append(CookieName, token, Cookie(CookieLifetime));

    internal static void DeleteCookie(HttpResponse response) =>
        response.Cookies.Append(CookieName, string.Empty, Cookie(TimeSpan.Zero));

    private static CookieOptions Cookie(TimeSpan lifetime) => new()
    {
        Path = "/",
        Secure = true,
        HttpOnly = true,
        SameSite = SameSiteMode.Strict,
        MaxAge = lifetime,
        IsEssential = true,
    };

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? token = null;
        if (Request.Headers.Authorization.Count > 0)
        {
            string header = Request.Headers.Authorization.ToString();
            token = header.StartsWith(Bearer, StringComparison.OrdinalIgnoreCase) ? header[Bearer.Length..].Trim() : null;
        }
        else if (Request.Cookies.TryGetValue(CookieName, out string? cookie))
        {
            token = cookie;
        }

        if (token is null || await accounts.FindDeviceAsync(token, Context.RequestAborted).ConfigureAwait(false) is not { } device)
        {
            return AuthenticateResult.NoResult();
        }

        contacts.Note(device.DeviceId);
        Context.Features.Set(device);
        ClaimsIdentity identity = new([new Claim(ClaimTypes.NameIdentifier, device.DeviceId.ToString())], Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Bearer";
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    }
}

public static class SignedInDevices
{
    /// <summary>The device always comes from the sign-in, never from the content of a request.</summary>
    public static SignedInDevice Device(this HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Features.Get<SignedInDevice>() ?? throw new InvalidOperationException("The endpoint needs a signed-in device.");
    }
}

/// <summary>Keeps other web pages from using a browser's sign-in.</summary>
internal static class OriginCheck
{
    /// <summary>A change from a browser must come from Nexus' own page. Browsers name the origin with
    /// every change; programs do not, and they have no cookie either.</summary>
    public static void UseOriginCheck(this WebApplication app)
    {
        string own = string.Empty;
        app.Use(async (context, next) =>
        {
            if (context.Entrance() == Entrance.Client && !HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
            {
                own = own.Length > 0 ? own : context.RequestServices.GetRequiredService<PublicAddress>().Origin;
                bool named = context.Request.Headers.Origin.Count > 0;
                if (named ? context.Request.Headers.Origin != own : DeviceSignIn.UsesCookie(context.Request))
                {
                    await Problems.Create(StatusCodes.Status403Forbidden, Problems.ForeignOrigin, $"Changes from a browser are accepted from {own} only.")
                        .ExecuteAsync(context).ConfigureAwait(false);
                    return;
                }
            }

            await next(context).ConfigureAwait(false);
        });
    }
}
