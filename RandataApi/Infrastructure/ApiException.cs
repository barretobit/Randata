namespace RandataApi.Infrastructure;

public sealed class ApiException(int statusCode, string detail) : Exception(detail)
{
    public int StatusCode => statusCode;

    public static ApiException NotFound(string detail) => new(StatusCodes.Status404NotFound, detail);

    public static ApiException BadRequest(string detail) => new(StatusCodes.Status400BadRequest, detail);

    public static ApiException Unprocessable(string detail) => new(StatusCodes.Status422UnprocessableEntity, detail);

    public static void ThrowIfReversed(DateOnly? from, DateOnly? to)
    {
        if (from > to) throw BadRequest("'from' must be less than or equal to 'to'.");
    }
}

public sealed record ErrorResponse(object Detail);
