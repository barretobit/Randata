using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RandataApi.Infrastructure;

/// <summary>Writes the date and time columns of the database as "2026-12-23 21:30:00".</summary>
public sealed class DatabaseDateTimeConverter : JsonConverter<DateTime>
{
    private const string Format = "yyyy-MM-dd HH:mm:ss";

    public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        DateTime.ParseExact(reader.GetString()!, Format, CultureInfo.InvariantCulture);

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString(Format, CultureInfo.InvariantCulture));
}
