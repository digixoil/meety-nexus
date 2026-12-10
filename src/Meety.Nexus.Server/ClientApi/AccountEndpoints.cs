using System.Globalization;
using System.Text.Json.Serialization;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Meety.Nexus.Server.ClientApi;

/// <summary>Signing in a device, the own account, and finding others.</summary>
public static class AccountEndpoints
{
    public sealed record EnrolRequest(string? Code, string? DeviceName);

    public sealed record DeviceAnswer(Guid Id, string Name);

    /// <param name="Device">This device.</param>
    /// <param name="User">The account it is signed in to.</param>
    /// <param name="Token">Only for programs. A browser gets a cookie that its pages cannot read.</param>
    public sealed record SignInAnswer(
        DeviceAnswer Device, Person User, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Token = null);

    public sealed record UsersAnswer(IReadOnlyList<Person> Users);

    internal static void MapClientApi(this WebApplication app)
    {
        RouteGroupBuilder api = app.MapGroup("/api/v1").At(Entrance.Client).RequireAuthorization();
        api.MapPost("/devices", EnrolAsync).AllowAnonymous().RequireRateLimiting(RequestLimits.Enrolment);
        api.MapGet("/me", Me);
        api.MapGet("/users", SearchAsync).RequireRateLimiting(RequestLimits.Search);
        api.MapCallEndpoints();
        api.MapEventEndpoints();
    }

    private static async Task<IResult> EnrolAsync(EnrolRequest request, AccountService accounts, HttpContext context)
    {
        // Otherwise the earlier device would stay behind without anybody who holds its token.
        if (context.User.Identity?.IsAuthenticated == true)
        {
            return Problems.Create(StatusCodes.Status409Conflict, Problems.AlreadySignedIn, "Already signed in. Sign out first.");
        }

        if (Names.Clean(request.DeviceName) is not { } name)
        {
            return Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidName, "The device needs a name with 1 to 64 visible characters.");
        }

        if (await accounts.EnrolAsync(request.Code, name, context.RequestAborted).ConfigureAwait(false) is not { } enrolment)
        {
            return Problems.Create(StatusCodes.Status400BadRequest, Problems.CodeNotValid, "The code is not valid. Ask for a new one.");
        }

        bool browser = context.Request.Headers.Origin.Count > 0;
        if (browser)
        {
            DeviceSignIn.WriteCookie(context.Response, enrolment.Token);
        }

        return TypedResults.Json(Answer(enrolment.Device) with { Token = browser ? null : enrolment.Token }, statusCode: StatusCodes.Status201Created);
    }

    private static Ok<SignInAnswer> Me(HttpContext context)
    {
        if (DeviceSignIn.UsesCookie(context.Request))
        {
            DeviceSignIn.WriteCookie(context.Response, context.Request.Cookies[DeviceSignIn.CookieName]!);
        }

        return TypedResults.Ok(Answer(context.Device()));
    }

    private static async Task<IResult> SearchAsync(string? search, AccountService accounts, HttpContext context)
    {
        string text = (search ?? string.Empty).Trim();
        if (new StringInfo(text).LengthInTextElements < AccountService.MinSearchLength || Names.Clean(text) is not { } clean)
        {
            return Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidSearch, "Search for 2 to 64 characters of a name.");
        }

        return TypedResults.Ok(new UsersAnswer(
            await accounts.SearchAsync(context.Device().User.Id, clean, context.RequestAborted).ConfigureAwait(false)));
    }

    private static SignInAnswer Answer(SignedInDevice device) => new(new DeviceAnswer(device.DeviceId, device.DeviceName), device.User);
}
