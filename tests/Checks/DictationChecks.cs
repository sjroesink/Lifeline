using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Npgsql;

static class DictationChecks
{
    const string Transcript = "Testopname";

    internal static async Task<WebApplication> StartFixture()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var mock = builder.Build();
        mock.MapPost("/inference", async (HttpRequest req) =>
        {
            var form = await req.ReadFormAsync();
            var file = form.Files.GetFile("file");
            if (
                form["language"] != "nl"
                || form["response_format"] != "json"
                || file?.ContentType != "audio/wav"
                || file.FileName != "dictation.wav"
            )
                return Results.BadRequest();
            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer);
            return buffer.ToArray().SequenceEqual(Wave())
                ? Results.Ok(new { text = Transcript })
                : Results.BadRequest();
        });
        await mock.StartAsync();
        return mock;
    }

    static byte[] Wave()
    {
        var wav = new byte[44 + 32000];
        "RIFF"u8.CopyTo(wav);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), wav.Length - 8);
        "WAVEfmt "u8.CopyTo(wav.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24), 16000);
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28), 32000);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32), 2);
        BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34), 16);
        "data"u8.CopyTo(wav.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40), wav.Length - 44);
        return wav;
    }

    internal static async Task Run(HttpClient api, NpgsqlConnection sql, string? speechFile)
    {
        var before = await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM entries");
        async Task<HttpResponseMessage> Post(byte[] bytes, string type = "audio/wav")
        {
            using var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue(type);
            return await api.PostAsync("ai/transcribe", content);
        }
        var wav = Wave();
        var expected =
            speechFile == null
                ? Transcript
                : Environment.GetEnvironmentVariable("LIFE_TEST_WHISPER_EXPECTED")
                    ?? throw new Exception(
                        "Set the expected phrase for the synthetic speech clip."
                    );
        using var success = await Post(
            speechFile == null ? wav : await File.ReadAllBytesAsync(speechFile)
        );
        success.EnsureSuccessStatusCode();
        if (
            (await success.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("text")
                .GetString()
                ?.Contains(expected, StringComparison.OrdinalIgnoreCase) != true
            || await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM entries") != before
        )
            throw new Exception(
                "Transcription must return editable text without creating an entry."
            );
        using var truncated = await Post(wav[..^1]);
        using var trailing = await Post([.. wav, 1]);
        using var unsupported = await Post(wav, "audio/mpeg");
        wav[22] = 2;
        using var stereo = await Post(wav);
        using var excessive = await Post(new byte[44 + 16000 * 2 * 60 + 1]);
        if (
            truncated.StatusCode != HttpStatusCode.BadRequest
            || trailing.StatusCode != HttpStatusCode.BadRequest
            || stereo.StatusCode != HttpStatusCode.BadRequest
            || unsupported.StatusCode != HttpStatusCode.UnsupportedMediaType
            || (int)excessive.StatusCode != 413
        )
            throw new Exception("Malformed or oversized audio must be rejected before inference.");
        Console.WriteLine(
            "OK local transcription contract, WAV validation and no implicit journal writes"
        );
    }
}
