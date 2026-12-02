using System.Buffers.Binary;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Life;

static class Dictation
{
    const int SampleRate = 16000;
    const int MaxSamples = 60 * SampleRate;

    internal static Uri? Endpoint(IConfiguration cfg) =>
        Uri.TryCreate(cfg["WHISPER_URL"], UriKind.Absolute, out var host)
        && host.Scheme is "http" or "https"
        && string.IsNullOrEmpty(host.UserInfo)
        && string.IsNullOrEmpty(host.Query)
        && string.IsNullOrEmpty(host.Fragment)
            ? new Uri(host.AbsoluteUri.TrimEnd('/') + "/inference")
            : null;

    internal static void Map(RouteGroupBuilder api) =>
        api.MapPost(
            "/ai/transcribe",
            async (
                HttpRequest request,
                IConfiguration cfg,
                IHttpClientFactory clients,
                CancellationToken ct
            ) =>
            {
                if (Endpoint(cfg) is not { } endpoint)
                    return Results.Conflict(
                        new { error = "Local transcription is not configured." }
                    );
                if (
                    !string.Equals(
                        request.ContentType,
                        "audio/wav",
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                    return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
                if (request.ContentLength > 44 + MaxSamples * 2)
                    return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                try
                {
                    var header = new byte[44];
                    await request.Body.ReadExactlyAsync(header, ct);
                    var size = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(40));
                    if (!ValidHeader(header, size))
                        return Results.BadRequest(
                            new
                            {
                                error = "Expected up to 60 seconds of 16 kHz mono PCM WAV audio.",
                            }
                        );
                    var wav = new byte[44 + size];
                    header.CopyTo(wav, 0);
                    await request.Body.ReadExactlyAsync(wav.AsMemory(44), ct);
                    if (await request.Body.ReadAsync(header.AsMemory(0, 1), ct) != 0)
                        return Results.BadRequest(
                            new { error = "Unexpected data after the audio." }
                        );
                    using var body = new MultipartFormDataContent();
                    var file = new ByteArrayContent(wav);
                    file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                    body.Add(file, "file", "dictation.wav");
                    body.Add(new StringContent("nl"), "language");
                    body.Add(new StringContent("json"), "response_format");
                    using var reply = await clients
                        .CreateClient("drafts")
                        .PostAsync(endpoint, body, ct);
                    if (!reply.IsSuccessStatusCode)
                        return Results.Problem("Local transcription failed.", statusCode: 502);
                    var output = await reply.Content.ReadFromJsonAsync<JsonElement>(ct);
                    if (output.String("text")?.Trim() is not { Length: > 0 and <= 8000 } text)
                        return Results.BadRequest(
                            new { error = "No usable transcript was returned." }
                        );
                    return Results.Ok(new { text });
                }
                catch (EndOfStreamException)
                {
                    return Results.BadRequest(new { error = "The audio was incomplete." });
                }
                catch (Exception e)
                    when (e is HttpRequestException or JsonException
                        || e is OperationCanceledException && !ct.IsCancellationRequested
                    )
                {
                    return Results.Problem(
                        "The local transcription server is unavailable.",
                        statusCode: 502
                    );
                }
            }
        ).WithBinaryBody("audio/wav");

    static bool ValidHeader(byte[] header, uint size) =>
        header.AsSpan(0, 4).SequenceEqual("RIFF"u8)
        && header.AsSpan(8, 8).SequenceEqual("WAVEfmt "u8)
        && header.AsSpan(36, 4).SequenceEqual("data"u8)
        && size is > 0 and <= MaxSamples * 2
        && size % 2 == 0
        && BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)) == 36 + size
        && BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16)) == 16
        && BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(20)) == 1
        && BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(22)) == 1
        && BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(24)) == SampleRate
        && BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(28)) == SampleRate * 2
        && BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(32)) == 2
        && BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(34)) == 16;
}
