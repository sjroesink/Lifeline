using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Life;

internal enum GoogleTimelineCollection { Segments, Signals }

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

    internal async IAsyncEnumerable<(GoogleTimelineCollection Collection, JsonDocument Record)> Read(
        Stream source, [EnumeratorCancellation] CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        var length = 0;
        var atStart = true;
        while (true)
        {
            var read = await source.ReadAsync(buffer.AsMemory(length), ct);
            length += read;
            var final = read == 0;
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
                if (!completed || consumed != length || seen.Count == 0)
                    throw new InvalidDataException("The file contains no supported Android Timeline collections.");
                yield break;
            }

            length -= consumed;
            buffer.AsSpan(consumed, length).CopyTo(buffer);
            if (length == buffer.Length)
            {
                if (buffer.Length >= MaxRecordBytes)
                    throw new InvalidDataException("An Android Timeline record exceeds the size limit.");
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
                    throw new InvalidDataException("An Android Timeline export must be a JSON object.");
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
                    : reader.ValueTextEquals("rawSignals"u8) ? GoogleTimelineCollection.Signals : null;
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
}
