using Microsoft.AspNetCore.Diagnostics;
using MySqlConnector;
using RandataApi.Data;
using RandataApi.Services;

namespace RandataApi.Infrastructure;

/// <summary>Turns every exception of a request into a JSON answer: { "detail": "..." }.</summary>
public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        var (statusCode, detail) = exception switch
        {
            ApiException error => (error.StatusCode, error.Message),
            JobAlreadyRunningException => (StatusCodes.Status409Conflict, exception.Message),
            YahooException => (StatusCodes.Status502BadGateway, exception.Message),
            DatabaseUnavailableException or MySqlException { IsTransient: true } =>
                (StatusCodes.Status503ServiceUnavailable, "The database is unavailable right now."),
            _ => (StatusCodes.Status500InternalServerError, "Internal Server Error"),
        };

        if (statusCode >= StatusCodes.Status500InternalServerError)
            logger.LogError(exception, "{Method} {Path} failed.", context.Request.Method, context.Request.Path);

        context.Response.StatusCode = statusCode;
        await context.Response.WriteAsJsonAsync(new ErrorResponse(detail), cancellationToken);
        return true;
    }
}
