namespace RandataApi.Infrastructure;

/// <summary>Ends a request with this status code and message. See <see cref="ApiExceptionHandler"/>.</summary>
public sealed class ApiException(int statusCode, string detail) : Exception(detail)
{
    public int StatusCode => statusCode;

    public static ApiException NotFound(string detail) => new(StatusCodes.Status404NotFound, detail);

    public static ApiException BadRequest(string detail) => new(StatusCodes.Status400BadRequest, detail);

    public static ApiException Unprocessable(string detail) => new(StatusCodes.Status422UnprocessableEntity, detail);
}

/// <summary>Body of every error answer.</summary>
public sealed record ErrorResponse(object Detail);
