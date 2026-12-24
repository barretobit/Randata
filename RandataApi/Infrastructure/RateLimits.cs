using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace RandataApi.Infrastructure;

/// <summary>Limits every visitor by address, so nobody can keep the API or its database busy alone.</summary>
public static class RateLimits
{
    /// <summary>For answers that can read very many rows: a visitor gets only some at the same time, the others wait.</summary>
    public const string LargeAnswers = "large-answers";

    private const int LargeAnswersAtOnce = 2;
    private const int LargeAnswersWaiting = 10;

    public static void Configure(RateLimiterOptions limiter)
    {
        limiter.OnRejected = RejectAsync;
        limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, (string Visitor, bool IsChange)>(LimitPerMinute);
        limiter.AddPolicy(LargeAnswers, context => RateLimitPartition.GetConcurrencyLimiter(
            VisitorOf(context),
            _ => new ConcurrencyLimiterOptions { PermitLimit = LargeAnswersAtOnce, QueueLimit = LargeAnswersWaiting }));
    }

    /// <summary>Requests that change something have a lower limit of their own.</summary>
    private static RateLimitPartition<(string Visitor, bool IsChange)> LimitPerMinute(HttpContext context)
    {
        var options = context.RequestServices.GetRequiredService<IOptions<RandataOptions>>().Value;
        var method = context.Request.Method;
        var isChange = !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsOptions(method);
        return RateLimitPartition.GetFixedWindowLimiter((VisitorOf(context), isChange), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = isChange ? options.ChangesPerMinute : options.RequestsPerMinute,
            Window = TimeSpan.FromMinutes(1),
        });
    }

    /// <summary>One IPv6 connection usually owns a whole /64 network, so all its addresses count as one visitor.</summary>
    private static string VisitorOf(HttpContext context) =>
        ClientAddress.Of(context) is { } address ? ClientAddress.NetworkOf(address, ipv4Bits: 32, ipv6Bits: 64).ToString() : "unknown";

    private static async ValueTask RejectAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        var response = context.HttpContext.Response;
        response.StatusCode = StatusCodes.Status429TooManyRequests;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait))
            response.Headers.RetryAfter = Math.Ceiling(wait.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        await response.WriteAsJsonAsync(new ErrorResponse("Too many requests. Please slow down."), cancellationToken);
    }
}
