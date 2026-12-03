using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

static class JournalPeriodChecks
{
    internal static async Task Run(HttpClient api)
    {
        var catalog = await api.GetFromJsonAsync<JsonElement>("entry-types");
        var keys = catalog
            .EnumerateArray()
            .Where(t => t.GetProperty("builtIn").GetBoolean())
            .Select(t => t.GetProperty("key").GetString())
            .ToHashSet();
        foreach (
            var name in new[]
            {
                "concentration",
                "stress",
                "motivation",
                "fatigue",
                "pain",
                "workload",
                "illness",
                "vacation",
                "supplement",
                "event",
            }
        )
            if (!keys.Contains("journal." + name))
                throw new Exception("A requested registration template is unavailable.");
        var id = Guid.NewGuid();
        var open = new
        {
            id,
            type = "journal.illness",
            typeVersion = 1,
            observedAt = "2014-03-29T23:30:00Z",
            recordedAt = "2014-03-30T06:00:00Z",
            zone = "Europe/Amsterdam",
            values = JsonSerializer.SerializeToElement(new { name = "Fixture period" }),
        };
        (await api.PostAsJsonAsync("entries", open)).EnsureSuccessStatusCode();
        async Task<bool> Visible(string date, bool ongoing)
        {
            var entries = await api.GetFromJsonAsync<JsonElement>(
                $"entries?day={date}&includeOngoing={ongoing}"
            );
            return entries.EnumerateArray().Any(e => e.GetProperty("id").GetGuid() == id);
        }
        if (
            await Visible("2014-03-29", true)
            || !await Visible("2014-03-30", false)
            || !await Visible("2014-04-04", true)
            || await Visible("2014-04-04", false)
        )
            throw new Exception(
                "An open period must carry forward only after its local start day and only in the requested view."
            );
        async Task<HttpStatusCode> Close(string lastDay)
        {
            using var request = new HttpRequestMessage(HttpMethod.Patch, "entries/" + id)
            {
                Content = JsonContent.Create(
                    open with
                    {
                        values = JsonSerializer.SerializeToElement(new { last_day = lastDay }),
                    }
                ),
            };
            request.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
            using var response = await api.SendAsync(request);
            return response.StatusCode;
        }
        if (
            await Close("2014-03-29") != HttpStatusCode.BadRequest
            || await Close("2014-04-02") != HttpStatusCode.OK
            || !await Visible("2014-04-02", true)
            || await Visible("2014-04-03", true)
        )
            throw new Exception(
                "An interval must include its local end day and reject a correction before its local start."
            );
        var rating = new
        {
            id = Guid.NewGuid(),
            open.typeVersion,
            open.observedAt,
            open.recordedAt,
            open.zone,
            type = "journal.stress",
            values = new { score = 5 },
        };
        (await api.PostAsJsonAsync("entries", rating)).EnsureSuccessStatusCode();
        if (
            (
                await api.PostAsJsonAsync(
                    "entries",
                    rating with
                    {
                        id = Guid.NewGuid(),
                        values = new { score = 6 },
                    }
                )
            ).StatusCode != HttpStatusCode.BadRequest
        )
            throw new Exception("Ratings must stay inside the template's subjective scale.");
        foreach (var key in new[] { "energy", "mood" })
        {
            var old = open with { id = Guid.NewGuid(), type = key, values = JsonSerializer.SerializeToElement(new { score = 3 }) };
            (await api.PostAsJsonAsync("entries", old)).EnsureSuccessStatusCode();
            var timed = old with { id = Guid.NewGuid(), typeVersion = 2,
                values = JsonSerializer.SerializeToElement(new { score = 4, end = "2014-03-31T00:01:00+02:00" }) };
            (await api.PostAsJsonAsync("entries", timed)).EnsureSuccessStatusCode();
            var next = await api.GetFromJsonAsync<JsonElement>("entries?day=2014-03-31&includeOngoing=true");
            if (!next.EnumerateArray().Any(e => e.GetProperty("id").GetGuid() == timed.id)
                || next.EnumerateArray().Any(e => e.GetProperty("id").GetGuid() == old.id))
                throw new Exception("Only the timed check-in should continue into the following day.");
            var invalid = timed with { id = Guid.NewGuid(), values = JsonSerializer.SerializeToElement(new { score = 2, end = old.observedAt }) };
            if ((await api.PostAsJsonAsync("entries", invalid)).StatusCode != HttpStatusCode.BadRequest
                || (await api.PostAsJsonAsync("entries", timed with { typeVersion = 1, id = Guid.NewGuid() })).StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Check-in end times must follow their start and use a supporting type version.");
        }
        Console.WriteLine(
            "OK subjective and event templates, open and corrected local-day periods across DST"
        );
    }
}
