using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Meety.Nexus.Server.Hosting;

/// <summary>How often something may be tried. There is no limit for everybody together, because one
/// stranger could use it up and keep all others out.</summary>
internal static class RequestLimits
{
    private const int Segments = 6;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    public static void AddRequestLimits(this IServiceCollection services) => services.AddRateLimiter(limiter =>
        limiter.OnRejected = async (rejected, _) =>
        {
            TimeSpan wait = rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan known) ? known : Window / Segments;
            await TooMany(rejected.HttpContext, wait).ExecuteAsync(rejected.HttpContext).ConfigureAwait(false);
        });

    public static IResult TooMany(HttpContext context, TimeSpan? wait = null)
    {
        context.Response.Headers.RetryAfter = Math.Ceiling((wait ?? (Window / Segments)).TotalSeconds).ToString(CultureInfo.InvariantCulture);
        return Problems.Create(StatusCodes.Status429TooManyRequests, Problems.TooManyRequests, "Too many attempts. Wait a moment.");
    }

    /// <summary>One connection at home has many IPv6 addresses, but one network of 64 bits.</summary>
    public static string Network(IPAddress? address)
    {
        if (address is null)
        {
            return string.Empty;
        }

        IPAddress plain = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return plain.AddressFamily == AddressFamily.InterNetworkV6 ? Convert.ToHexString(plain.GetAddressBytes(), 0, 8) : plain.ToString();
    }

    public static RateLimitPartition<T> PerMinute<T>(T who, int limit) where T : notnull => Per(Window, who, limit);

    public static RateLimitPartition<T> Per<T>(TimeSpan window, T who, int limit) where T : notnull =>
        RateLimitPartition.GetSlidingWindowLimiter(who, _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = limit,
            Window = window,
            SegmentsPerWindow = Segments,
            QueueLimit = 0,
        });
}
