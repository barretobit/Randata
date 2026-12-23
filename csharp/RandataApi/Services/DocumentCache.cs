using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace RandataApi.Services;

/// <summary>
/// A gzip-compressed JSON answer. The tag is made from the content, so it stays the same after a restart or a
/// reload that changed nothing, and browsers need not download the answer again.
/// </summary>
public sealed record GzippedDocument(byte[] Content, string Tag);

/// <summary>
/// Large JSON answers, built and compressed once and then kept until the price cache is loaded again.
/// Built one at a time: requests for the same document share one build, and memory use stays low.
/// </summary>
public sealed class DocumentCache(PriceCache priceCache, IOptions<JsonOptions> jsonOptions) : IDisposable
{
    // The host stops the app near 256 MB. The documents prepared after a load take about 15 MB of this, the rest
    // is for the answers to other questions. When full, those go first, the ones not used for longest before others.
    private const long MaxTotalBytes = 24 * 1024 * 1024;

    private readonly MemoryCache documents = new(new MemoryCacheOptions { SizeLimit = MaxTotalBytes });
    private readonly SemaphoreSlim buildLock = new(1, 1);

    /// <summary>The gzip-compressed JSON of a document, built only when it is not kept already.</summary>
    /// <param name="name">Identifies the document.</param>
    /// <param name="build">Makes the content.</param>
    /// <param name="priority">High for the documents the websites always need.</param>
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
            documents.Set(key, document, new MemoryCacheEntryOptions { Size = document.Content.Length, Priority = priority });
            return document;
        }
        finally
        {
            buildLock.Release();
        }
    }

    /// <summary>Frees the memory of every document.</summary>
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
