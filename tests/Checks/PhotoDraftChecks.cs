using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Life;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

static class PhotoDraftChecks
{
    sealed class Provider : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage req,
            CancellationToken ct
        )
        {
            Bodies.Add(await req.Content!.ReadAsStringAsync(ct));
            const string modelReply = """
                {"entries":[{"status":"observed","type":"mood","values":{"score":2}},
                 {"status":"observed","type":"meal","observedAt":"2025-01-01T10:00","values":{"name":"Fruit","ingredients":[{"name":"Pear","grams":85,"kcal":130,"portionOrigin":"measured"},{"name":"Peel"}]}}]}
                """;
            var local = req.RequestUri!.Host == "model.example.test";
            if (
                !local
                && (
                    req.RequestUri.Host != "generativelanguage.googleapis.com"
                    || !req.Headers.Contains("x-goog-api-key")
                )
            )
                throw new Exception("Unexpected external photo request.");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = local
                    ? JsonContent.Create(new { message = new { content = modelReply } })
                    : JsonContent.Create(
                        new
                        {
                            candidates = new[]
                            {
                                new
                                {
                                    content = new { parts = new[] { new { text = modelReply } } },
                                },
                            },
                        }
                    ),
            };
        }
    }

    internal static async Task Run()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["OLLAMA_URL"] = "http://model.example.test",
                ["OLLAMA_VISION_MODEL"] = "local-vision",
                ["GEMINI_KEY"] = "fixture",
                ["GEMINI_VISION_MODEL"] = "external-vision",
            }
        );
        var provider = new Provider();
        builder.Services.AddSingleton(TimeZoneInfo.Utc);
        builder.Services.AddHttpClient("drafts").ConfigurePrimaryHttpMessageHandler(() => provider);
        await using var app = builder.Build();
        DraftAssistant.Map(app.MapGroup("/api/v1"));
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single() + "/api/v1/") };
        var photo = new MealPixels(2, 1, [1, 2, 3, 200, 201, 202]);
        const string reference = "2025-01-01T14:00:00Z";
        string? otherApproval = null;
        foreach (var target in new[] { "local", "external" })
        {
            var input = new DraftRequest(target, "", reference, Photo: photo);
            int before = provider.Bodies.Count;
            using var previewResponse = await http.PostAsJsonAsync("ai/drafts/preview", input);
            previewResponse.EnsureSuccessStatusCode();
            var preview = await previewResponse.Content.ReadFromJsonAsync<JsonElement>();
            var payload = preview.GetProperty("payload").GetString()!;
            var approval = preview.GetProperty("approval").GetString()!;
            var body = JsonSerializer.Deserialize<JsonElement>(payload);
            if (payload.Contains("Reference time:") || payload.Contains("Time zone:"))
                throw new Exception(
                    "Photo-only requests must omit the owner's reference time and zone."
                );
            var png =
                target == "local"
                    ? body.GetProperty("messages")[0].GetProperty("images")[0]
                    : body.GetProperty("contents")[0]
                        .GetProperty("parts")[1]
                        .GetProperty("inlineData")
                        .GetProperty("data");
            VerifyPixels(png.GetBytesFromBase64(), photo);
            foreach (
                var changed in new[]
                {
                    input with
                    {
                        Approval = otherApproval,
                    },
                    input with
                    {
                        Approval = approval,
                        Text = "Changed note",
                    },
                    input with
                    {
                        Approval = approval,
                        Photo = photo with { Rgb = [1, 2, 4, 200, 201, 202] },
                    },
                }
            )
                if (
                    (await http.PostAsJsonAsync("ai/drafts", changed)).StatusCode
                    != HttpStatusCode.BadRequest
                )
                    throw new Exception(
                        "Photo, recipient and note changes require a fresh approval."
                    );
            if (provider.Bodies.Count != before)
                throw new Exception("Preview must stay local.");
            using var processed = await http.PostAsJsonAsync(
                "ai/drafts",
                input with
                {
                    Approval = approval,
                }
            );
            processed.EnsureSuccessStatusCode();
            var drafts = await processed.Content.ReadFromJsonAsync<JsonElement>();
            var ingredients = drafts[0].GetProperty("values").GetProperty("ingredients");
            if (
                drafts.GetArrayLength() != 1
                || drafts[0].GetProperty("observedAt").ValueKind != JsonValueKind.Null
                || ingredients[0].GetProperty("portionOrigin").GetString() != "estimated"
                || ingredients[0].TryGetProperty("kcal", out _)
                || ingredients[1].TryGetProperty("grams", out _)
                || provider.Bodies.Count != before + 1
                || provider.Bodies[^1] != payload
            )
                throw new Exception(
                    "Deliver exactly the approved pixels and return editable meal estimates."
                );
            otherApproval = approval;
        }
        foreach (
            var invalid in new[]
            {
                new MealPixels(769, 1, []),
                new MealPixels(0, 0, []),
                new MealPixels(1, 1, [1, 2, 3, 4]),
            }
        )
        {
            try
            {
                invalid.ToPng();
            }
            catch (ArgumentException)
            {
                continue;
            }
            throw new Exception("Malformed photo dimensions or pixel lengths must be rejected.");
        }
        Console.WriteLine(
            "OK local and external photo contracts, metadata-free pixels, exact approved delivery and estimated meal portions"
        );
    }

    static void VerifyPixels(byte[] png, MealPixels source)
    {
        var chunks = new List<string>();
        for (int i = 8; i < png.Length; )
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(i));
            var type = Encoding.ASCII.GetString(png, i + 4, 4);
            chunks.Add(type);
            if (type == "IDAT")
            {
                using var bytes = new MemoryStream(png, i + 8, length);
                using var zlib = new ZLibStream(bytes, CompressionMode.Decompress);
                using var result = new MemoryStream();
                zlib.CopyTo(result);
                if (!result.ToArray().SequenceEqual(new byte[] { 0 }.Concat(source.Rgb)))
                    throw new Exception("The outbound pixels differ from the selected photo.");
            }
            i += length + 12;
        }
        if (!chunks.SequenceEqual(new[] { "IHDR", "IDAT", "IEND" }))
            throw new Exception("The image must contain only essential PNG chunks.");
    }
}
