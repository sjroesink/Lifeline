using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Life;

internal enum GoogleTimelineCollection { Segments, Signals, Locations, Objects }

// Read one source record at a time. A long location history may be hundreds of MiB.
internal sealed class GoogleTimelineJson
{
    const int MaxRecordBytes = 8 * 1024 * 1024;
    JsonReaderState state = new(new JsonReaderOptions { MaxDepth = 48 });
    readonly HashSet<GoogleTimelineCollection> seen = [];
    GoogleTimelineCollection? pending;
    GoogleTimelineCollection? collection;
    bool started;
    bool completed;
    internal IReadOnlySet<GoogleTimelineCollection> Collections => seen;

    internal async IAsyncEnumerable<(GoogleTimelineCollection Collection, JsonDocument Record)> Read(
        Stream source, long? expectedBytes, [EnumeratorCancellation] CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        var length = 0;
        long totalRead = 0;
        var atStart = true;
        while (true)
        {
            var read = await source.ReadAsync(buffer.AsMemory(length), ct);
            length += read;
            totalRead += read;
            var final = read == 0;
            if (totalRead > expectedBytes || (final && expectedBytes != null && totalRead != expectedBytes))
                throw new InvalidDataException("A Timeline archive entry has an unexpected size.");
            var consumed = 0;
            if (atStart)
            {
                if (length < 3 && !final) continue;
                if (length >= 3 && buffer[0] == 0xef && buffer[1] == 0xbb && buffer[2] == 0xbf)
                    consumed = 3;
                atStart = false;
            }
            int used;
            while (TakeNext(buffer.AsSpan(consumed, length - consumed), final, out used, out var item))
            {
                consumed += used;
                yield return item;
            }
            consumed += used;
            if (final)
            {
                if (!completed || consumed != length)
                    throw new InvalidDataException("The Timeline JSON document is incomplete.");
                yield break;
            }

            length -= consumed;
            buffer.AsSpan(consumed, length).CopyTo(buffer);
            if (length == buffer.Length)
            {
                if (buffer.Length >= MaxRecordBytes)
                    throw new InvalidDataException("A Timeline record exceeds the size limit.");
                Array.Resize(ref buffer, buffer.Length * 2);
            }
        }
    }

    bool TakeNext(ReadOnlySpan<byte> data, bool final, out int consumed,
        out (GoogleTimelineCollection Collection, JsonDocument Record) item)
    {
        var reader = new Utf8JsonReader(data, final, state);
        item = default;
        while (true)
        {
            consumed = (int)reader.BytesConsumed;
            state = reader.CurrentState;
            if (!reader.Read())
            {
                consumed = (int)reader.BytesConsumed;
                state = reader.CurrentState;
                return false;
            }

            if (!started)
            {
                if (reader.TokenType != JsonTokenType.StartObject)
                    throw new InvalidDataException("A Timeline export must be a JSON object.");
                started = true;
                continue;
            }

            if (collection is { } current && reader.CurrentDepth == 2)
            {
                if (!JsonDocument.TryParseValue(ref reader, out var document)) return false;
                item = (current, document!);
                consumed = (int)reader.BytesConsumed;
                state = reader.CurrentState;
                return true;
            }

            if (reader.CurrentDepth == 0 && reader.TokenType == JsonTokenType.EndObject)
                completed = true;
            if (reader.CurrentDepth != 1) continue;
            if (reader.TokenType == JsonTokenType.PropertyName)
            {
                pending = reader.ValueTextEquals("semanticSegments"u8) ? GoogleTimelineCollection.Segments
                    : reader.ValueTextEquals("rawSignals"u8) ? GoogleTimelineCollection.Signals
                    : reader.ValueTextEquals("locations"u8) ? GoogleTimelineCollection.Locations
                    : reader.ValueTextEquals("timelineObjects"u8) ? GoogleTimelineCollection.Objects : null;
            }
            else if (pending is { } next)
            {
                if (reader.TokenType != JsonTokenType.StartArray || !seen.Add(next))
                    throw new InvalidDataException("A Timeline collection must appear once as a JSON array.");
                collection = next;
                pending = null;
            }
            else if (reader.TokenType == JsonTokenType.EndArray)
                collection = null;
        }
    }

    internal static DateTimeOffset? Instant(JsonElement value, JsonElement reportedOffset = default)
    {
        // A wall-clock value without an offset cannot safely be assigned to the host time zone.
        var text = String(value);
        if (text == null || (!text.EndsWith('Z') &&
            (text.Length < 6 || text[^6] is not ('+' or '-') || text[^3] != ':')) ||
            !DateTimeOffset.TryParseExact(text, "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var instant) || instant.UtcDateTime.Year is < 1970 or > 9998)
            return null;
        return Number(reportedOffset, -840, 840) is double minutes && minutes == Math.Truncate(minutes)
            ? instant.ToOffset(TimeSpan.FromMinutes(minutes))
            : instant;
    }

    internal static JsonElement Property(JsonElement row, string key) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var value) ? value : default;

    internal static string? String(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static double? Number(JsonElement value, double minimum = double.MinValue, double maximum = double.MaxValue)
    {
        var parsed = value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetDouble(out var number) => number,
            JsonValueKind.String when double.TryParse(value.GetString(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var number) => number,
            _ => double.NaN
        };
        return double.IsFinite(parsed) && parsed >= minimum && parsed <= maximum ? parsed : null;
    }
}
