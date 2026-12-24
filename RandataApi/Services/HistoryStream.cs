using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using RandataApi.Data;

namespace RandataApi.Services;

/// <summary>Sends the stored bars while it reads them, so the whole table is never in memory.</summary>
public sealed class HistoryStream(PriceStore priceStore, IOptions<JsonOptions> jsonOptions)
{
    private const int RowsPerFlush = 2_000;

    /// <summary>Stops reading the database when the client goes away.</summary>
    public async Task WriteAllBarsAsync(HttpResponse response, int limit, CancellationToken cancellationToken)
    {
        await using var bars = priceStore.StreamAllBarsAsync(limit).GetAsyncEnumerator(cancellationToken);
        // Read before the answer starts, so an unreachable database is still answered with a proper error.
        var hasBar = await bars.MoveNextAsync();

        response.ContentType = "application/json";
        await using var json = new Utf8JsonWriter(response.BodyWriter);
        json.WriteStartObject();
        json.WriteStartArray("data");
        var count = 0;
        DateOnly? from = null, to = null;
        while (hasBar)
        {
            var bar = bars.Current;
            JsonSerializer.Serialize(json, bar, jsonOptions.Value.JsonSerializerOptions);
            from = from is null || bar.Date < from ? bar.Date : from;
            to = to is null || bar.Date > to ? bar.Date : to;
            if (++count % RowsPerFlush == 0) await response.BodyWriter.FlushAsync(cancellationToken);
            hasBar = await bars.MoveNextAsync();
        }
        json.WriteEndArray();
        json.WriteNumber("count", count);
        json.WriteString("from", from?.ToString("yyyy-MM-dd"));
        json.WriteString("to", to?.ToString("yyyy-MM-dd"));
        json.WriteEndObject();
    }
}
