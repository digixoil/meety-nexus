using Meety.Nexus.Server.Storage;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.HttpResults;
using Npgsql;

namespace Meety.Nexus.Server.Hosting;

/// <summary>Errors as ProblemDetails. The <c>type</c> is part of the API and never changes its
/// meaning; the texts may.</summary>
public static class Problems
{
    private const string Prefix = "urn:meety-nexus:";

    public const string SignInRequired = Prefix + "sign-in-required";
    public const string ForeignOrigin = Prefix + "foreign-origin";
    public const string TooManyRequests = Prefix + "too-many-requests";
    public const string Busy = Prefix + "busy";
    public const string Unavailable = Prefix + "unavailable";
    public const string ResultUnknown = Prefix + "result-unknown";
    public const string InvalidName = Prefix + "invalid-name";
    public const string InvalidSearch = Prefix + "invalid-search";
    public const string CodeNotValid = Prefix + "code-not-valid";
    public const string AlreadySignedIn = Prefix + "already-signed-in";
    public const string LoginNameTaken = Prefix + "login-name-taken";
    public const string UserNotFound = Prefix + "user-not-found";
    public const string UserDisabled = Prefix + "user-disabled";

    public static ProblemHttpResult Create(int status, string type, string title) =>
        TypedResults.Problem(statusCode: status, type: type, title: title);

    internal static void AddProblems(this IServiceCollection services)
    {
        services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            if (context.ProblemDetails.Status == StatusCodes.Status401Unauthorized)
            {
                (context.ProblemDetails.Type, context.ProblemDetails.Title) = (SignInRequired, "Sign in first.");
            }
        });
        services.AddExceptionHandler<StorageProblems>();

        // The same answer in every environment; otherwise development reports bad input as a crash.
        services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);
    }

    /// <summary>A database that is busy or away is no mistake of the server.</summary>
    private sealed class StorageProblems : IExceptionHandler
    {
        public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
        {
            (string Type, string Title)? problem = exception switch
            {
                ChangeRefusedException { Refusal: ChangeRefusal.Busy } => (Busy, "Busy. Try again."),
                ChangeRefusedException => (Unavailable, "Not available at the moment. Try again."),
                ChangeUncertainException => (ResultUnknown, "It is not known whether this was saved. Check before trying again."),
                _ when Unreachable(exception) => (Unavailable, "Not available at the moment. Try again."),
                _ => null,
            };
            if (problem is null)
            {
                return false;
            }

            if (problem.Value.Type != ResultUnknown)
            {
                httpContext.Response.Headers.RetryAfter = "1";
            }

            await Create(StatusCodes.Status503ServiceUnavailable, problem.Value.Type, problem.Value.Title).ExecuteAsync(httpContext).ConfigureAwait(false);
            return true;
        }

        private static bool Unreachable(Exception? exception) =>
            exception is not null && (exception is NpgsqlException and not PostgresException
                || exception is PostgresException { SqlState: ['5', '7', 'P', ..] or ['0', '8', ..] }
                || Unreachable(exception.InnerException));
    }
}
