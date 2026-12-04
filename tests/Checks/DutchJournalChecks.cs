using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Npgsql;

static class DutchJournalChecks
{
    public static async Task Run(HttpClient api, NpgsqlConnection sql, string model)
    {
        const string reference = "2026-03-29T17:00:00Z";
        const string provider = "local";
        var fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "dutch-journal.json");
        using var corpus = JsonDocument.Parse(await File.ReadAllTextAsync(fixture));
        var failures = new List<string>();
        var before = await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM entries");
        foreach (var item in corpus.RootElement.EnumerateArray())
        {
            var name = item.GetProperty("name").GetString();
            var text = item.GetProperty("text").GetString()!;
            var input = new
            {
                provider,
                text,
                reference,
            };
            using var preview = await api.PostAsJsonAsync("ai/drafts/preview", input);
            preview.EnsureSuccessStatusCode();
            var approval = (await preview.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("approval")
                .GetString();
            using var altered = await api.PostAsJsonAsync(
                "ai/drafts",
                new
                {
                    provider,
                    text = text + "!",
                    reference,
                    approval,
                }
            );
            if (altered.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Sending altered input must require a new preview.");
            var watch = Stopwatch.StartNew();
            using var reply = await api.PostAsJsonAsync(
                "ai/drafts",
                new
                {
                    provider,
                    text,
                    reference,
                    approval,
                }
            );
            if (!reply.IsSuccessStatusCode)
            {
                throw new Exception(
                    $"Local model failed for {name} (HTTP {(int)reply.StatusCode}): "
                        + await reply.Content.ReadAsStringAsync()
                );
            }
            var drafts = await reply.Content.ReadFromJsonAsync<JsonElement[]>() ?? [];
            var expected = item.GetProperty("expected");
            var pass =
                drafts.Length == expected.GetArrayLength()
                && expected
                    .EnumerateArray()
                    .All(target => drafts.Count(draft => Matches(target, draft, text)) == 1);
            Console.WriteLine(
                $"{(pass ? "OK" : "FAIL")} {name} ({watch.Elapsed.TotalSeconds:F1}s)"
            );
            if (!pass)
            {
                // This benchmark uses only the explicitly synthetic corpus above.
                failures.Add($"{name}: {JsonSerializer.Serialize(drafts)}");
            }
        }
        if (await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM entries") != before)
            throw new Exception("Unconfirmed drafts changed the journal.");
        if (failures.Count > 0)
            throw new Exception(model + " failed: " + string.Join("; ", failures));
        Console.WriteLine($"OK Dutch journal corpus using {model}, no unconfirmed entries stored");
    }

    static bool Matches(JsonElement expected, JsonElement draft, string text)
    {
        if (
            draft.GetProperty("type").GetString() != expected.GetProperty("type").GetString()
            || draft.GetProperty("fragment").GetString() is not { Length: > 0 } fragment
            || !text.Contains(fragment, StringComparison.Ordinal)
        )
            return false;
        var timestamp = draft.GetProperty("observedAt").GetString();
        var instant = expected.GetProperty("observedAt").GetString();
        if (
            instant == null
                ? timestamp != null
                : !DateTimeOffset.TryParse(timestamp, out var actual)
                    || actual != DateTimeOffset.Parse(instant)
        )
            return false;
        if (expected.TryGetProperty("dayHint", out var day)
            && (draft.GetProperty("dayHint").ValueKind != JsonValueKind.Object
                || draft.GetProperty("dayHint").GetProperty("day").GetString() != day.GetString()))
            return false;
        if (expected.TryGetProperty("clocks", out var clocks) &&
            (draft.GetProperty("clockHint").ValueKind != JsonValueKind.Object ||
             !JsonElement.DeepEquals(draft.GetProperty("clockHint").GetProperty("clocks"), clocks))) return false;
        var fields = draft.GetProperty("values");
        if (
            expected.TryGetProperty("values", out var required)
            && required
                .EnumerateObject()
                .Any(p =>
                    !fields.TryGetProperty(p.Name, out var actual)
                    || !JsonElement.DeepEquals(p.Value, actual)
                )
        )
            return false;
        return !expected.TryGetProperty("absent", out var absent)
            || absent.EnumerateArray().All(p => !fields.TryGetProperty(p.GetString()!, out _));
    }
}
