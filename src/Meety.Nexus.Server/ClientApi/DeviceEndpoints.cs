using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.ClientApi;

/// <summary>The devices of the own user.</summary>
public static class DeviceEndpoints
{
    /// <param name="Id">Of the device.</param>
    /// <param name="Name">Chosen by the user.</param>
    /// <param name="EnrolledAt">When it signed in.</param>
    /// <param name="LastContactAt">Can be up to an hour older than the truth.</param>
    /// <param name="Connected">It listens now and can be called.</param>
    /// <param name="Current">It is the device that asks.</param>
    public sealed record OwnDeviceAnswer(Guid Id, string Name, DateTimeOffset EnrolledAt, DateTimeOffset LastContactAt, bool Connected, bool Current);

    /// <param name="Devices">The newest first.</param>
    public sealed record DevicesAnswer(IReadOnlyList<OwnDeviceAnswer> Devices);

    public sealed record RenameDeviceRequest(string? Name);

    /// <param name="Code">Works once. It is shown only in this answer.</param>
    /// <param name="Url">Opens the web client with the code filled in. Browsers do not send the part after # to servers.</param>
    /// <param name="SecondsLeft">Whole seconds until the code expires.</param>
    public sealed record OwnCodeAnswer(string Code, string Url, int SecondsLeft);

    internal static void MapDeviceEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/devices", ListAsync).WithName("Devices").WithSummary("The devices of the own user");
        api.MapPatch("/devices/{id:guid}", RenameAsync).WithName("RenameDevice").WithSummary("Rename an own device")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);
        api.MapDelete("/devices/{id:guid}", RemoveAsync).WithName("RemoveDevice").WithSummary("Sign out an own device")
            .WithDescription("It loses its access at once. An unused code of the user stops working.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound);
        api.MapDelete("/devices/current", SignOutAsync).WithName("SignOut").WithSummary("Sign out this device")
            .WithDescription("An unused code of the user stops working. If this is the last device, only the operator can let the user back in.")
            .Produces(StatusCodes.Status204NoContent);
        api.MapPost("/devices/codes", CreateCodeAsync).RequireRateLimiting(RequestLimits.Codes)
            .WithName("CreateCode").WithSummary("Create a one-time code for another device of the own user")
            .WithDescription("An earlier code that was not used stops working.")
            .Produces<OwnCodeAnswer>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status429TooManyRequests);
    }

    private static async Task<DevicesAnswer> ListAsync(DeviceService devices, HttpContext context)
    {
        SignedInDevice me = context.Device();
        return new DevicesAnswer([.. (await devices.ListAsync(me.User.Id, context.RequestAborted).ConfigureAwait(false)).Select(device =>
            new OwnDeviceAnswer(device.Id, device.Name, device.EnrolledAt, device.LastContactAt, device.Connected, device.Id == me.DeviceId))]);
    }

    private static async Task<IResult> RenameAsync(Guid id, RenameDeviceRequest request, DeviceService devices, HttpContext context) =>
        Names.Clean(request.Name) is not { } name
            ? Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidName, "The device needs a name with 1 to 64 visible characters.")
            : await devices.RenameAsync(context.Device(), id, name, context.RequestAborted).ConfigureAwait(false) ? TypedResults.NoContent() : NotFound();

    private static async Task<IResult> RemoveAsync(Guid id, DeviceService devices, HttpContext context)
    {
        SignedInDevice me = context.Device();
        if (!await devices.RemoveAsync(me, id, context.RequestAborted).ConfigureAwait(false))
        {
            return NotFound();
        }

        if (id == me.DeviceId && DeviceSignIn.UsesCookie(context.Request))
        {
            DeviceSignIn.DeleteCookie(context.Response);
        }

        return TypedResults.NoContent();
    }

    private static Task<IResult> SignOutAsync(DeviceService devices, HttpContext context) => RemoveAsync(context.Device().DeviceId, devices, context);

    private static async Task<IResult> CreateCodeAsync(AccountService accounts, IOptions<AccountOptions> options, PublicAddress address, HttpContext context)
    {
        SignedInDevice me = context.Device();
        TimeSpan validity = TimeSpan.FromMinutes(options.Value.OwnCodeMinutes);

        // Without a refusal: somebody who is signed in exists and is not disabled.
        NewCode code = (await accounts.CreateCodeAsync(me.User.Id, validity, me, context.RequestAborted).ConfigureAwait(false)).Code!;
        return TypedResults.Json(new OwnCodeAnswer(code.Code, address.SignInLink(code.Code), (int)validity.TotalSeconds), statusCode: StatusCodes.Status201Created);
    }

    private static ProblemHttpResult NotFound() => Problems.Create(StatusCodes.Status404NotFound, Problems.DeviceNotFound, "There is no such device.");
}
