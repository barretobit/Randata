using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace RandataApi.Services;

/// <summary>The tag is made from the content, so browsers keep their copy when a reload changed nothing.</summary>
public sealed record GzippedDocument(byte[] Content, string Tag);

/// <summary>Large JSON answers, compressed once and kept until the prices are loaded again.</summary>
public sealed class DocumentCache(PriceCache priceCache, IOptions<JsonOptions> jsonOptions) : IDisposable
{
    // The host stops the app near 256 MB. The documents prepared after a load take about 15 MB of this.
    private const long MaxTotalBytes = 24 * 1024 * 1024;

    private readonly MemoryCache documents = new(new MemoryCacheOptions { SizeLimit = MaxTotalBytes });
    private readonly SemaphoreSlim buildLock = new(1, 1);

    /// <summary>Builds one document at a time, so memory use stays low.</summary>
    public async Task<GzippedDocument> GetAsync(
        string name, Func<Task<object>> build, CacheItemPriority priority = CacheItemPriority.Normal)
    {
        // The load time is part of the key, so a document of older prices is never served after a reload.
        var key = (name, priceCache.LoadedAt);
        if (documents.TryGetValue(key, out GzippedDocument? document)) return document!;

        await buildLock.WaitAsync();
        try
        {
            if (documents.TryGetValue(key, out document)) return document!;
            document = Compress(await build());
            // Prices loaded in the meantime: the document may be a mix of old and new ones, so it is not kept.
            if (key.LoadedAt == priceCache.LoadedAt)
                documents.Set(key, document, new MemoryCacheEntryOptions { Size = document.Content.Length, Priority = priority });
            return document;
        }
        finally
        {
            buildLock.Release();
        }
    }

    public void Clear() => documents.Clear();

    public void Dispose()
    {
        documents.Dispose();
        buildLock.Dispose();
    }

    private GzippedDocument Compress(object document)
    {
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Optimal))
            JsonSerializer.Serialize(gzip, document, jsonOptions.Value.JsonSerializerOptions);
        var content = compressed.ToArray();
        return new GzippedDocument(content, Convert.ToHexString(SHA256.HashData(content), 0, 16));
    }
}
