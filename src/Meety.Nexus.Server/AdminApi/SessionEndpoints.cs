using Meety.Nexus.Server.Administration;
using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Meety.Nexus.Server.AdminApi;

/// <summary>Signing in to Nexus Admin.</summary>
public static class SessionEndpoints
{
    public sealed record AdminSignInRequest(string? Name, string? Password);

    /// <param name="Code">From the setup link, the part after #.</param>
    /// <param name="Password">12 to 128 characters.</param>
    public sealed record SetupRequest(string? Code, string? Password);

    public sealed record PasswordRequest(string? Password);

    /// <param name="Name">Of the administrator.</param>
    public sealed record SessionAnswer(string Name);

    internal static void MapSessionEndpoints(this RouteGroupBuilder api)
    {
        RouteGroupBuilder session = api.MapGroup(string.Empty).At(Entrance.Admin);
        session.MapPost("/session", SignInAsync).AllowAnonymous().RequireRateLimiting(AdminEndpoints.SignIn)
            .WithName("AdminSignIn").WithSummary("Sign in")
            .WithDescription("Sets the cookie. The answer is the same for an unknown name and a wrong password.")
            .Produces<SessionAnswer>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status429TooManyRequests);
        session.MapPost("/setup", SetupAsync).AllowAnonymous().RequireRateLimiting(AdminEndpoints.SignIn)
            .WithName("Setup").WithSummary("Set a password with the code from a setup link, and sign in")
            .Produces<SessionAnswer>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status429TooManyRequests);
        session.MapGet("/session", (HttpContext context) => TypedResults.Ok(new SessionAnswer(Who(context).Name)))
            .WithName("AdminSession").WithSummary("Who is signed in");
        session.MapDelete("/session", SignOutAsync).WithName("AdminSignOut").WithSummary("Sign out").Produces(StatusCodes.Status204NoContent);
        session.MapPost("/session/confirmation", ConfirmAsync).WithName("ConfirmPassword").WithSummary("Enter the password again")
            .WithDescription("Needed before something dangerous, if it was not entered in the last 10 minutes. Without it such a request is answered with `confirmation-required`.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status429TooManyRequests);
        session.MapPut("/me/password", ChangePasswordAsync).WithName("ChangePassword").WithSummary("Change the own password")
            .WithDescription("Ends the other sessions of this administrator. Needs a confirmation.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);
    }

    private static SignedInAdministrator Who(HttpContext context) =>
        context.Features.Get<SignedInAdministrator>() ?? throw new InvalidOperationException("The endpoint needs a signed-in administrator.");

    private static async Task<IResult> SignInAsync(AdminSignInRequest request, AdminSessions sessions, HttpContext context)
    {
        (PasswordOutcome outcome, NewSession? session) = await sessions.SignInAsync(request.Name, request.Password, context.RequestAborted).ConfigureAwait(false);
        return session is null ? Refused(context, outcome, "Name or password is wrong.") : SignedIn(context, session);
    }

    private static async Task<IResult> SetupAsync(SetupRequest request, AdminSessions sessions, HttpContext context)
    {
        if (!AdminSessions.IsPossiblePassword(request.Password))
        {
            return InvalidPassword();
        }

        return await sessions.FinishSetupAsync(request.Code, request.Password!, context.RequestAborted).ConfigureAwait(false) is { } session
            ? SignedIn(context, session)
            : Problems.Create(StatusCodes.Status400BadRequest, Problems.CodeNotValid, "This link is not valid. Ask for a new one.");
    }

    private static async Task<IResult> SignOutAsync(AdminSessions sessions, HttpContext context)
    {
        await sessions.SignOutAsync(context.Actor(), context.RequestAborted).ConfigureAwait(false);
        AdministratorSignIn.SignOut(context.Response);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> ConfirmAsync(PasswordRequest request, AdminSessions sessions, HttpContext context)
    {
        PasswordOutcome outcome = await sessions.ConfirmAsync(context.Actor(), request.Password, context.RequestAborted).ConfigureAwait(false);
        return outcome is PasswordOutcome.Done ? TypedResults.NoContent() : Refused(context, outcome, "The password is wrong.");
    }

    private static async Task<IResult> ChangePasswordAsync(PasswordRequest request, AdminSessions sessions, HttpContext context)
    {
        if (!AdminSessions.IsPossiblePassword(request.Password))
        {
            return InvalidPassword();
        }

        await sessions.ChangePasswordAsync(context.Actor(), request.Password!, context.RequestAborted).ConfigureAwait(false);
        return TypedResults.NoContent();
    }

    private static JsonHttpResult<SessionAnswer> SignedIn(HttpContext context, NewSession session)
    {
        AdministratorSignIn.SignIn(context, session);
        return TypedResults.Json(new SessionAnswer(session.Who.Name), statusCode: StatusCodes.Status201Created);
    }

    private static ProblemHttpResult InvalidPassword() => Problems.Create(
        StatusCodes.Status400BadRequest, Problems.InvalidPassword, $"A password has {AdminSessions.MinPasswordLength} to {AdminSessions.MaxPasswordLength} characters.");

    private static IResult Refused(HttpContext context, PasswordOutcome outcome, string title) => outcome is PasswordOutcome.TooManyAttempts
        ? RequestLimits.TooMany(context)
        : Problems.Create(StatusCodes.Status400BadRequest, Problems.WrongPassword, title);
}
