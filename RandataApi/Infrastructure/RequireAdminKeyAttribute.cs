using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;

namespace RandataApi.Infrastructure;

/// <summary>
/// Lets a request through only with the right X-Admin-Key header.
/// Without a configured key every admin endpoint is disabled.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RequireAdminKeyAttribute : Attribute, IAuthorizationFilter
{
    public const string HeaderName = "X-Admin-Key";

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var adminKey = context.HttpContext.RequestServices.GetRequiredService<IOptions<RandataOptions>>().Value.AdminKey;
        if (string.IsNullOrEmpty(adminKey))
            throw new ApiException(StatusCodes.Status503ServiceUnavailable, "Admin endpoints are disabled: AdminKey is not configured.");

        // Compared in constant time, so the answer time does not reveal how much of a guess is right.
        var sentKey = context.HttpContext.Request.Headers[HeaderName].ToString();
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(sentKey), Encoding.UTF8.GetBytes(adminKey)))
            throw new ApiException(StatusCodes.Status403Forbidden, "Invalid admin key.");
    }
}
