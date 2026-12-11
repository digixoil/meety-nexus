using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Meety.Nexus.Server.Accounts;
using Meety.Nexus.Server.Calls;
using Meety.Nexus.Server.Hosting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Meety.Nexus.Server.ClientApi;

/// <summary>How often something may be tried. There is no limit for everybody together, because one
/// stranger could use it up and keep all others out.</summary>
internal static class RequestLimits
{
    public const string Enrolment = "enrolment";
    public const string Codes = "codes";
    public const string Search = "search";
    public const string Calls = "calls";

    private const int Segments = 6;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    public static void AddRequestLimits(this IServiceCollection services) => services.AddRateLimiter(limiter =>
    {
        limiter.AddPolicy(Enrolment, context => PerMinute(Network(context.Connection.RemoteIpAddress), Settings(context).EnrolmentsPerMinute));
        limiter.AddPolicy(Codes, context => PerMinute(context.Device().User.Id, Settings(context).CodesPerMinute));
        limiter.AddPolicy(Search, context => PerMinute(context.Device().User.Id, Settings(context).SearchesPerMinute));
        limiter.AddPolicy(Calls, context => PerMinute(
            context.Device().User.Id, context.RequestServices.GetRequiredService<IOptions<CallOptions>>().Value.StartsPerMinute));
        limiter.OnRejected = async (rejected, _) =>
        {
            TimeSpan wait = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan known) ? known : Window / Segments;
            rejected.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(wait.TotalSeconds).ToString(CultureInfo.InvariantCulture);
            await Problems.Create(StatusCodes.Status429TooManyRequests, Problems.TooManyRequests, "Too many attempts. Wait a moment.")
                .ExecuteAsync(rejected.HttpContext).ConfigureAwait(false);
        };
    });

    /// <summary>One connection at home has many IPv6 addresses, but one network of 64 bits.</summary>
    internal static string Network(IPAddress? address)
    {
        if (address is null)
        {
            return string.Empty;
        }

        IPAddress plain = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return plain.AddressFamily == AddressFamily.InterNetworkV6 ? Convert.ToHexString(plain.GetAddressBytes(), 0, 8) : plain.ToString();
    }

    private static AccountOptions Settings(HttpContext context) => context.RequestServices.GetRequiredService<IOptions<AccountOptions>>().Value;

    private static RateLimitPartition<T> PerMinute<T>(T who, int limit) where T : notnull =>
        RateLimitPartition.GetSlidingWindowLimiter(who, _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = limit,
            Window = Window,
            SegmentsPerWindow = Segments,
            QueueLimit = 0,
        });
}
