using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace RandataApi.Infrastructure;

/// <summary>Adds the X-Admin-Key header to the API documentation, so the admin endpoints can be tried from /docs.</summary>
public sealed class AdminKeyDocumentTransformer : IOpenApiDocumentTransformer
{
    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        document.Info.Title = "Randata Finance API";
        document.Info.Version = ApiVersion.Version;
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes[RequireAdminKeyAttribute.HeaderName] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = RequireAdminKeyAttribute.HeaderName,
        };
        return Task.CompletedTask;
    }
}
