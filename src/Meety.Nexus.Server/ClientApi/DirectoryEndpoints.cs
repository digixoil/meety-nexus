using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Hosting;

namespace Meety.Nexus.Server.ClientApi;

/// <summary>The people whom the own user has chosen to find again quickly.</summary>
public static class DirectoryEndpoints
{
    /// <param name="Id">To call the person.</param>
    /// <param name="LoginName">Unique.</param>
    /// <param name="DisplayName">For people to read.</param>
    /// <param name="Picture">The version of the picture; <c>null</c> if there is none.</param>
    /// <param name="CanCall">The person has not been disabled.</param>
    public sealed record ContactAnswer(Guid Id, string LoginName, string DisplayName, string? Picture, bool CanCall);

    /// <param name="Users">By name.</param>
    public sealed record DirectoryAnswer(IReadOnlyList<ContactAnswer> Users);

    internal static void MapDirectoryEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/directory", ListAsync).WithName("Directory").WithSummary("The personal directory of the own user")
            .WithDescription("Nobody else can see it, and being in it gives no rights.");
        api.MapPut("/directory/{id:guid}", AddAsync).WithName("AddToDirectory").WithSummary("Add a user to the personal directory")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound);
        api.MapDelete("/directory/{id:guid}", RemoveAsync).WithName("RemoveFromDirectory").WithSummary("Remove a user from the personal directory")
            .Produces(StatusCodes.Status204NoContent);
    }

    private static async Task<DirectoryAnswer> ListAsync(DirectoryService directory, HttpContext context) =>
        new([.. (await directory.ListAsync(context.Device(), context.RequestAborted).ConfigureAwait(false))
            .Select(contact => new ContactAnswer(contact.Person.Id, contact.Person.LoginName, contact.Person.DisplayName, contact.Person.Picture, contact.CanBeCalled))]);

    private static async Task<IResult> AddAsync(Guid id, DirectoryService directory, HttpContext context) =>
        await directory.AddAsync(context.Device(), id, context.RequestAborted).ConfigureAwait(false)
            ? TypedResults.NoContent()
            : Problems.Create(StatusCodes.Status404NotFound, Problems.UserNotFound, "There is no such user.");

    private static async Task<IResult> RemoveAsync(Guid id, DirectoryService directory, HttpContext context)
    {
        await directory.RemoveAsync(context.Device(), id, context.RequestAborted).ConfigureAwait(false);
        return TypedResults.NoContent();
    }
}
