using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Administration;
using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.AdminApi;

/// <summary>Users, their codes and their devices.</summary>
public static class UserEndpoints
{
    /// <param name="LoginName">Unique, in any case.</param>
    /// <param name="DisplayName">What others see. Missing: the login name.</param>
    /// <param name="Email">E-mail address. It counts as confirmed, and other users do not see it.</param>
    public sealed record CreateUserRequest(string? LoginName, string? DisplayName = null, string? Email = null);

    /// <summary>Only what is named changes.</summary>
    /// <param name="LoginName">Unique, in any case.</param>
    /// <param name="DisplayName">What others see.</param>
    /// <param name="Disabled">Disabling signs out all devices and ends the present call. Enabling brings no device back.</param>
    /// <param name="Email">E-mail address, or an empty text to remove it. It counts as confirmed, and the address from before gets a mail. Needs a confirmation.</param>
    public sealed record ChangeUserRequest(string? LoginName = null, string? DisplayName = null, bool? Disabled = null, string? Email = null);

    /// <param name="Users">By login name.</param>
    /// <param name="More">There are more. Ask again with the last login name as <c>after</c>.</param>
    public sealed record UsersAnswer(IReadOnlyList<UserInfo> Users, bool More);

    /// <param name="Devices">The newest first.</param>
    public sealed record UserDevicesAnswer(IReadOnlyList<DeviceInfo> Devices);

    /// <param name="Removed">How many devices there were.</param>
    public sealed record RemovedAnswer(int Removed);

    /// <param name="Code">Shown only in this answer.</param>
    /// <param name="Url">Opens the communication client with the code filled in. Browsers do not send
    /// the part after # to servers.</param>
    /// <param name="ExpiresAt">Afterwards a new code is needed.</param>
    public sealed record CodeAnswer(string Code, string Url, DateTimeOffset ExpiresAt);

    internal static void MapUserEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/users", ListAsync).WithName("Users").WithSummary("Users by login name, 50 at a time")
            .WithDescription("`search`: a part of a name. `loginName`: exactly this one.")
            .Produces<UsersAnswer>().ProducesProblem(StatusCodes.Status400BadRequest);
        api.MapPost("/users", CreateAsync).WithName("CreateUser").WithSummary("Create a user")
            .Produces<UserInfo>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status409Conflict);

        RouteGroupBuilder user = api.MapGroup("/users/{id:guid}");
        user.ProducesProblem(StatusCodes.Status404NotFound);
        user.MapGet(string.Empty, FindAsync).WithName("User").WithSummary("One user").Produces<UserInfo>();
        user.MapPatch(string.Empty, ChangeAsync).WithName("ChangeUser").WithSummary("Change, disable or enable a user")
            .Produces<UserInfo>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status409Conflict);
        user.MapDelete(string.Empty, DeleteAsync).WithName("DeleteUser").WithSummary("Delete a user with everything that belongs to them")
            .WithDescription("Ends the present call. The calls of other people stay in their history, without a name. Needs a confirmation.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status403Forbidden);
        user.MapPost("/code", CreateCodeAsync).WithName("CreateUserCode").WithSummary("Create a one-time code for a user")
            .WithDescription("An earlier code that was not used stops working. Needs a confirmation.")
            .Produces<CodeAnswer>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status409Conflict);
        user.MapDelete("/code", WithdrawCodeAsync).WithName("WithdrawUserCode").WithSummary("Withdraw the unused code of a user")
            .Produces(StatusCodes.Status204NoContent);
        user.MapGet("/picture/{version}", PictureAsync).WithName("PictureOfUser").WithSummary("The picture of a user")
            .Produces<byte[]>(StatusCodes.Status200OK, PictureFormat.Jpeg, PictureFormat.Png);
        user.MapDelete("/picture", RemovePictureAsync).WithName("RemoveUserPicture").WithSummary("Remove the picture of a user")
            .Produces(StatusCodes.Status204NoContent);
        user.MapGet("/devices", DevicesAsync).WithName("UserDevices").WithSummary("The devices of a user").Produces<UserDevicesAnswer>();
        user.MapDelete("/devices", RemoveAllDevicesAsync).WithName("RemoveUserDevices").WithSummary("Sign out all devices of a user")
            .WithDescription("An unused code of the user stops working too.").Produces<RemovedAnswer>();
        user.MapDelete("/devices/{deviceId:guid}", RemoveDeviceAsync).WithName("RemoveUserDevice").WithSummary("Sign out one device of a user")
            .WithDescription("An unused code of the user stops working too.").Produces(StatusCodes.Status204NoContent);
    }

    private static async Task<IResult> ListAsync(
        string? search, string? loginName, string? after, UserAdministration users, CancellationToken cancellationToken)
    {
        if (loginName is not null)
        {
            return TypedResults.Ok(new UsersAnswer(await users.FindAsync(loginName, cancellationToken).ConfigureAwait(false) is { } one ? [one] : [], false));
        }

        if (!string.IsNullOrWhiteSpace(search) && Names.Clean(search) is null)
        {
            return Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidSearch, "Search for up to 64 characters of a name.");
        }

        (IReadOnlyList<UserInfo> found, bool more) = await users.ListAsync(search, after, cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(new UsersAnswer(found, more));
    }

    private static async Task<IResult> FindAsync(Guid id, UserAdministration users, CancellationToken cancellationToken) =>
        await users.FindAsync(id, cancellationToken).ConfigureAwait(false) is { } user ? TypedResults.Ok(user) : Refused(AdministrationOutcome.UnknownUser);

    private static async Task<IResult> CreateAsync(CreateUserRequest request, UserAdministration users, HttpContext context, CancellationToken cancellationToken)
    {
        if (NameProblem(request.LoginName, request.DisplayName ?? request.LoginName) is { } problem)
        {
            return problem;
        }

        if (!IsEmail(request.Email, out string? email))
        {
            return InvalidEmail();
        }

        string displayName = Names.Clean(request.DisplayName ?? request.LoginName)!;
        (AdministrationOutcome outcome, UserInfo? user) = await users.CreateAsync(
            context.Actor(), request.LoginName!, displayName, string.IsNullOrEmpty(email) ? null : email, cancellationToken).ConfigureAwait(false);
        return user is null ? Refused(outcome) : TypedResults.Json(user, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> ChangeAsync(
        Guid id, ChangeUserRequest request, UserAdministration users, HttpContext context, CancellationToken cancellationToken)
    {
        if (NameProblem(request.LoginName ?? "unchanged", request.DisplayName ?? "unchanged") is { } problem)
        {
            return problem;
        }

        if (!IsEmail(request.Email, out string? email))
        {
            return InvalidEmail();
        }

        AdministrationOutcome outcome = await users.ChangeAsync(
            context.Actor(), id, new UserChange(request.LoginName, request.DisplayName is null ? null : Names.Clean(request.DisplayName), request.Disabled, email), cancellationToken).ConfigureAwait(false);
        return outcome is AdministrationOutcome.Done ? await FindAsync(id, users, cancellationToken).ConfigureAwait(false) : Refused(outcome);
    }

    private static async Task<IResult> DeleteAsync(Guid id, UserAdministration users, HttpContext context, CancellationToken cancellationToken) =>
        NoContentOr(await users.DeleteAsync(context.Actor(), id, cancellationToken).ConfigureAwait(false));

    private static async Task<IResult> CreateCodeAsync(
        Guid id, UserAdministration users, IOptions<AccountOptions> options, PublicAddress address, HttpContext context, CancellationToken cancellationToken)
    {
        (AdministrationOutcome outcome, NewCode? code) = await users
            .CreateCodeAsync(context.Actor(), id, TimeSpan.FromHours(options.Value.CodeHours), cancellationToken).ConfigureAwait(false);
        return code is null
            ? Refused(outcome)
            : TypedResults.Json(new CodeAnswer(code.Code, address.SignInLink(code.Code), code.ExpiresAt), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> WithdrawCodeAsync(Guid id, UserAdministration users, HttpContext context, CancellationToken cancellationToken) =>
        NoContentOr(await users.WithdrawCodeAsync(context.Actor(), id, cancellationToken).ConfigureAwait(false));

    private static async Task<IResult> PictureAsync(Guid id, string version, PictureService pictures, HttpContext context)
    {
        if (await pictures.FindAsync(id, version, context.RequestAborted).ConfigureAwait(false) is not { } file)
        {
            return Problems.Create(StatusCodes.Status404NotFound, Problems.PictureNotFound, "There is no such picture.");
        }

        Pages.Keep(context);
        return TypedResults.Bytes(file.Content, file.Type);
    }

    private static async Task<IResult> RemovePictureAsync(Guid id, UserAdministration users, HttpContext context, CancellationToken cancellationToken) =>
        NoContentOr(await users.RemovePictureAsync(context.Actor(), id, cancellationToken).ConfigureAwait(false));

    private static async Task<IResult> DevicesAsync(Guid id, UserAdministration users, DeviceService devices, CancellationToken cancellationToken) =>
        await users.FindAsync(id, cancellationToken).ConfigureAwait(false) is null
            ? Refused(AdministrationOutcome.UnknownUser)
            : TypedResults.Ok(new UserDevicesAnswer(await devices.ListAsync(id, cancellationToken).ConfigureAwait(false)));

    private static async Task<IResult> RemoveAllDevicesAsync(Guid id, UserAdministration users, HttpContext context, CancellationToken cancellationToken)
    {
        (AdministrationOutcome outcome, int removed) = await users.RemoveDevicesAsync(context.Actor(), id, null, cancellationToken).ConfigureAwait(false);
        return outcome is AdministrationOutcome.Done ? TypedResults.Ok(new RemovedAnswer(removed)) : Refused(outcome);
    }

    private static async Task<IResult> RemoveDeviceAsync(
        Guid id, Guid deviceId, UserAdministration users, HttpContext context, CancellationToken cancellationToken) =>
        NoContentOr((await users.RemoveDevicesAsync(context.Actor(), id, deviceId, cancellationToken).ConfigureAwait(false)).Outcome);

    private static IResult NoContentOr(AdministrationOutcome outcome) => outcome is AdministrationOutcome.Done ? TypedResults.NoContent() : Refused(outcome);

    private static ProblemHttpResult? NameProblem(string? loginName, string? displayName) =>
        Names.LoginKey(loginName) is null ? Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidName, Names.LoginNameRule)
        : Names.Clean(displayName) is null ? Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidName, "A display name has 1 to 64 visible characters.")
        : null;

    /// <param name="wanted">From the request: <c>null</c> is not named, empty removes it.</param>
    /// <param name="email">As it is stored.</param>
    private static bool IsEmail(string? wanted, out string? email)
    {
        email = string.IsNullOrWhiteSpace(wanted) ? wanted?.Trim() : EmailAddresses.Clean(wanted);
        return (wanted is null) == (email is null);
    }

    private static ProblemHttpResult InvalidEmail() =>
        Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidEmail, "Enter an e-mail address like name@example.com.");

    private static ProblemHttpResult Refused(AdministrationOutcome outcome) => outcome switch
    {
        AdministrationOutcome.UnknownUser => Problems.Create(StatusCodes.Status404NotFound, Problems.UserNotFound, "There is no such user."),
        AdministrationOutcome.UnknownDevice => Problems.Create(StatusCodes.Status404NotFound, Problems.DeviceNotFound, "There is no such device."),
        AdministrationOutcome.LoginNameTaken => Problems.Create(StatusCodes.Status409Conflict, Problems.LoginNameTaken, "This login name is taken."),
        AdministrationOutcome.EmailTaken => Problems.Create(StatusCodes.Status409Conflict, Problems.EmailTaken, "Another user has this address."),
        AdministrationOutcome.UserDisabled => Problems.Create(StatusCodes.Status409Conflict, Problems.UserDisabled, "This user is disabled."),
        _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
    };
}
