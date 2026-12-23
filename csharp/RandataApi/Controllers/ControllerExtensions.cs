using System.IO.Compression;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using RandataApi.Services;

namespace RandataApi.Controllers;

public static class ControllerExtensions
{
    /// <summary>
    /// Sends a gzip-compressed JSON document as it is, or unpacked to the rare client that does not accept gzip.
    /// A browser that still has the same document gets a short 304 answer instead.
    /// </summary>
    public static FileResult GzippedJson(this ControllerBase controller, GzippedDocument document)
    {
        const string contentType = "application/json";
        // Weak: the same tag stands for the compressed and the unpacked document.
        var tag = new EntityTagHeaderValue($"\"{document.Tag}\"", isWeak: true);
        // Browsers keep the document, but ask every time whether it is still the newest.
        controller.Response.Headers.CacheControl = "no-cache";
        controller.Response.Headers.Append(HeaderNames.Vary, HeaderNames.AcceptEncoding);

        if (!controller.Request.Headers.AcceptEncoding.ToString().Contains("gzip", StringComparison.OrdinalIgnoreCase))
        {
            var unpacked = new GZipStream(new MemoryStream(document.Content), CompressionMode.Decompress);
            return controller.File(unpacked, contentType, lastModified: null, entityTag: tag);
        }
        controller.Response.Headers.ContentEncoding = "gzip";
        return controller.File(document.Content, contentType, lastModified: null, entityTag: tag);
    }
}
