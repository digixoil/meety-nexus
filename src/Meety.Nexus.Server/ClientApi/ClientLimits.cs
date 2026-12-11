using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.ClientApi;

/// <summary>The limits of the Client API.</summary>
internal static class ClientLimits
{
    public const string Enrolment = "enrolment";
    public const string Codes = "codes";
    public const string Search = "search";
    public const string Calls = "calls";

    public static void AddClientLimits(this IServiceCollection services) => services.Configure<RateLimiterOptions>(limiter =>
    {
        limiter.AddPolicy(Enrolment, context => RequestLimits.PerMinute(
            RequestLimits.Network(context.Connection.RemoteIpAddress), Settings(context).EnrolmentsPerMinute));
        limiter.AddPolicy(Codes, context => RequestLimits.PerMinute(context.Device().User.Id, Settings(context).CodesPerMinute));
        limiter.AddPolicy(Search, context => RequestLimits.PerMinute(context.Device().User.Id, Settings(context).SearchesPerMinute));
        limiter.AddPolicy(Calls, context => RequestLimits.PerMinute(
            context.Device().User.Id, context.RequestServices.GetRequiredService<IOptions<CallOptions>>().Value.StartsPerMinute));
    });

    private static AccountOptions Settings(HttpContext context) => context.RequestServices.GetRequiredService<IOptions<AccountOptions>>().Value;
}
