using System.Security.Claims;
using System.Text.Encodings.Web;
using Meety.Nexus.Server.Accounts;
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
    public sealed record CreateUserRequest(string? LoginName, string? DisplayName);

    public sealed record UsersAnswer(IReadOnlyList<Person> Users);

    /// <param name="Code">Shown only in this answer.</param>
    /// <param name="Url">Opens the communication client with the code filled in. Browsers do not send
    /// the part after # to servers.</param>
    /// <param name="ExpiresAt">Afterwards a new code is needed.</param>
    public sealed record CodeAnswer(string Code, string Url, DateTimeOffset ExpiresAt);

    internal static void MapAdminEndpoints(this WebApplication app)
    {
        RouteGroupBuilder api = app.MapGroup(Entrances.AdministrationPath + "/v1")
            .At(Entrance.Local)
            .RequireAuthorization(new AuthorizationPolicyBuilder(LocalOperatorSignIn.SchemeName).RequireAuthenticatedUser().Build());
        api.MapPost("/users", CreateUserAsync);
        api.MapGet("/users", FindUserAsync);
        api.MapPost("/users/{id:guid}/code", CreateCodeAsync);
    }

    private static async Task<IResult> CreateUserAsync(CreateUserRequest request, AccountService accounts, CancellationToken cancellationToken)
    {
        if (Names.LoginKey(request.LoginName) is null)
        {
            return Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidName, Names.LoginNameRule);
        }

        if (Names.Clean(request.DisplayName ?? request.LoginName) is not { } displayName)
        {
            return Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidName, "A display name has 1 to 64 visible characters.");
        }

        return await accounts.CreateUserAsync(request.LoginName!, displayName, cancellationToken).ConfigureAwait(false) is { } user
            ? TypedResults.Json(user, statusCode: StatusCodes.Status201Created)
            : Problems.Create(StatusCodes.Status409Conflict, Problems.LoginNameTaken, "This login name is taken.");
    }

    private static async Task<UsersAnswer> FindUserAsync(string loginName, AccountService accounts, CancellationToken cancellationToken) =>
        new(await accounts.FindUserAsync(loginName, cancellationToken).ConfigureAwait(false) is { } user ? [user] : []);

    private static async Task<IResult> CreateCodeAsync(
        Guid id, AccountService accounts, IOptions<AccountOptions> options, PublicAddress address, CancellationToken cancellationToken)
    {
        (NewCode? code, CodeRefusal? refusal) = await accounts
            .CreateCodeAsync(id, TimeSpan.FromHours(options.Value.CodeHours), cancellationToken).ConfigureAwait(false);
        return refusal switch
        {
            CodeRefusal.UnknownUser => Problems.Create(StatusCodes.Status404NotFound, Problems.UserNotFound, "There is no such user."),
            CodeRefusal.UserDisabled => Problems.Create(StatusCodes.Status409Conflict, Problems.UserDisabled, "This user is disabled."),
            _ => TypedResults.Json(new CodeAnswer(code!.Code, $"{address.Origin}/#code={code.Code}", code.ExpiresAt), statusCode: StatusCodes.Status201Created),
        };
    }
}
