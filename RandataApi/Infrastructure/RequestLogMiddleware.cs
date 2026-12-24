using System.Diagnostics;
using RandataApi.Models;
using RandataApi.Services;

namespace RandataApi.Infrastructure;

/// <summary>Notes every answered request for the request_logs table. Refused ones (HTTP 429) never get here.</summary>
public sealed class RequestLogMiddleware(RequestDelegate next, RequestLogWriter writer)
{
    // The lengths of the database columns.
    private const int MaxMethodLength = 10;
    private const int MaxTextLength = 255;

    public async Task InvokeAsync(HttpContext context)
    {
        // Monitoring services ask every few minutes. That would hide everybody else.
        if (context.Request.Path.StartsWithSegments("/health"))
        {
            await next(context);
            return;
        }

        var start = Stopwatch.GetTimestamp();
        await next(context);
        writer.Add(Describe(context, Stopwatch.GetElapsedTime(start)));
    }

    /// <summary>
    /// The website that sent the request, for example https://barretobit.github.io. Null for a program, or an address
    /// typed into a browser. A program can also send a made-up website, a browser cannot.
    /// </summary>
    public static string? SourceOf(IHeaderDictionary headers) =>
        WebsiteOf(headers.Origin.ToString()) ?? WebsiteOf(headers.Referer.ToString());

    private static string? WebsiteOf(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var website) && website.Scheme is "http" or "https"
            ? website.GetLeftPart(UriPartial.Authority)
            : null;

    private static RequestLogEntry Describe(HttpContext context, TimeSpan duration)
    {
        var request = context.Request;
        return new RequestLogEntry
        {
            RecordedAt = DateTime.UtcNow,
            Method = Shorten(request.Method, MaxMethodLength),
            Path = Shorten(request.Path.ToString()),
            StatusCode = context.Response.StatusCode,
            DurationMs = (long)duration.TotalMilliseconds,
            Source = SourceOf(request.Headers) is { } source ? Shorten(source) : null,
            UserAgent = request.Headers.UserAgent.ToString() is { Length: > 0 } userAgent ? Shorten(userAgent) : null,
            ClientAddress = ClientAddress.Of(context)?.ToString(),
        };
    }

    private static string Shorten(string text, int maxLength = MaxTextLength) => text.Length <= maxLength ? text : text[..maxLength];
}
