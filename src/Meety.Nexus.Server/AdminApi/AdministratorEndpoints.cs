using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Administration;
using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Meety.Nexus.Server.AdminApi;

/// <summary>Who may administer. Only for the command line on the server.</summary>
public static class AdministratorEndpoints
{
    public sealed record CreateAdministratorRequest(string? Name);

    /// <param name="Administrators">By name.</param>
    public sealed record AdministratorsAnswer(IReadOnlyList<AdministratorInfo> Administrators);

    /// <param name="Url">Opens Nexus Admin to set a password. Shown only in this answer.</param>
    /// <param name="ExpiresAt">Afterwards a new link is needed.</param>
    public sealed record SetupLinkAnswer(string Url, DateTimeOffset ExpiresAt);

    internal static void MapAdministratorEndpoints(this RouteGroupBuilder api)
    {
        RouteGroupBuilder administrators = api.MapGroup("/administrators").At(Entrance.Local);
        administrators.MapGet(string.Empty, async (Administrators all, CancellationToken cancellationToken) =>
            TypedResults.Ok(new AdministratorsAnswer(await all.ListAsync(cancellationToken).ConfigureAwait(false))));
        administrators.MapPost(string.Empty, CreateAsync);
        administrators.MapPost("/{id:guid}/reset", ResetAsync);
        administrators.MapDelete("/{id:guid}", RemoveAsync);
    }

    private static async Task<IResult> CreateAsync(
        CreateAdministratorRequest request, Administrators administrators, AdminAddress address, CancellationToken cancellationToken) =>
        address.Origin is null ? Off()
        : Names.LoginKey(request.Name) is null ? Problems.Create(StatusCodes.Status400BadRequest, Problems.InvalidName, Names.LoginNameRule)
        : await administrators.CreateAsync(request.Name!, cancellationToken).ConfigureAwait(false) is { } code ? Link(address, code)
        : Problems.Create(StatusCodes.Status409Conflict, Problems.LoginNameTaken, "There is an administrator with this name. For a new link: admin reset.");

    private static async Task<IResult> ResetAsync(Guid id, Administrators administrators, AdminAddress address, CancellationToken cancellationToken) =>
        address.Origin is null ? Off()
        : await administrators.ResetAsync(id, cancellationToken).ConfigureAwait(false) is { } code ? Link(address, code)
        : Unknown();

    private static async Task<IResult> RemoveAsync(Guid id, Administrators administrators, CancellationToken cancellationToken) =>
        await administrators.RemoveAsync(id, cancellationToken).ConfigureAwait(false) ? TypedResults.NoContent() : Unknown();

    private static JsonHttpResult<SetupLinkAnswer> Link(AdminAddress address, NewCode code) =>
        TypedResults.Json(new SetupLinkAnswer(address.SetupLink(code.Code)!, code.ExpiresAt), statusCode: StatusCodes.Status201Created);

    private static ProblemHttpResult Unknown() =>
        Problems.Create(StatusCodes.Status404NotFound, Problems.AdministratorNotFound, "There is no such administrator.");

    private static ProblemHttpResult Off() => Problems.Create(
        StatusCodes.Status409Conflict, Problems.AdministrationOff, $"Nexus Admin is switched off. Set {AdminOptions.SectionName}:{nameof(AdminOptions.PublicBaseUrl)} first.");
}
