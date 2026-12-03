using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace Life;

record Point(string Metric, DateTime At, double? Value, string? State, string Unit);

record Night(DateTime? Start, DateTime? End, int? Seconds, double? Score);

record Batch(string Dataset, JsonElement Raw, List<Point> Points, Night? Night = null);

sealed class SourceProblem(string message, bool auth = false, TimeSpan? delay = null)
    : Exception(message)
{
    public bool Authentication { get; } = auth;
    public TimeSpan? RetryDelay { get; } = delay;
}

sealed class SourceReader(
    IHttpClientFactory factory,
    IDataProtectionProvider keys,
    TimeZoneInfo zone
)
{
    string? cachedToken,
        cachedSecret;
    DateTime tokenUntil;

    public async Task<List<Batch>> Fetch(SourceRow source, DateOnly day, CancellationToken ct,
        IReadOnlyList<HomeEntityPeriod>? earlierEntities = null)
    {
        using var client = factory.CreateClient("sources");
        if (source.Kind is "weather" or "air")
            return [await Weather.Read(source, day, client, zone, ct)];
        var midnight = Database.Midnight(day, zone);
        if (source.Kind == "ha")
        {
            var key = keys.CreateProtector("source-credentials").Unprotect(source.Secret);
            var end = Database.Midnight(day.AddDays(1), zone);
            var start = midnight;
            var batches = new List<Batch>();
            foreach (var period in earlierEntities ?? [])
            {
                if (period.Until <= start) continue;
                var until = period.Until < end ? period.Until : end;
                await ReadWindow(source with { Entity = period.Entity }, start, until);
                start = until;
                if (start == end) break;
            }
            if (start < end) await ReadWindow(source, start, end);
            return batches;

            async Task ReadWindow(SourceRow mapped, DateTime from, DateTime until)
            {
                var path = "/api/history/period/" + Uri.EscapeDataString(from.ToString("O"))
                    + "?filter_entity_id=" + Uri.EscapeDataString(mapped.Entity)
                    + "&end_time=" + Uri.EscapeDataString(until.ToString("O"))
                    + "&significant_changes_only=0";
                var data = await Read(client, mapped.BaseUrl + path, key, ct);
                var bounded = earlierEntities is { Count: > 0 };
                var history = ParseHome(data, mapped, bounded ? from : null, bounded ? until : null);
                batches.Add(history);
                if (history.Points.Count > 0 || until >= DateTime.UtcNow) return;
                // Recorder statistics describe the main state, even for an entity with numeric attributes.
                batches.Add(mapped.Attribute != null
                    ? new("hourly-unsupported", JsonSerializer.SerializeToElement(Array.Empty<object>()), [])
                    : await HomeStatistics.Read(mapped, key, from, until, ct));
            }
        }
        var date = day.ToString("yyyy-MM-dd");
        Task<JsonElement> Get(string path) => Garmin(client, source.BaseUrl, source.Secret, path, ct);
        if (source.Kind == "garmin-extra")
        {
            return [await GarminExtra.Read(source.Entity, date, midnight, Get)];
        }
        return
        [
            ParseSleep(await Get("/sleep-service/sleep/dailySleep?date=" + date), midnight),
            ParseHrv(await Get("/hrv-service/hrv/" + date), midnight),
            ParseHeart(
                await Get("/wellness-service/wellness/dailyHeartRate?date=" + date),
                midnight
            ),
        ];
    }

    internal async Task<JsonElement> Garmin(HttpClient client, string baseUrl, string protectedKey, string path, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            if (
                cachedSecret != protectedKey
                || DateTime.UtcNow >= tokenUntil
                || cachedToken == null
            )
            {
                using var request = new HttpRequestMessage(
                    HttpMethod.Post,
                    baseUrl
                        + "/personalapitoken-service/personal-api/personal-api-key/token"
                );
                var key = keys.CreateProtector("source-credentials").Unprotect(protectedKey);
                request.Headers.Authorization = new AuthenticationHeaderValue("ApiKey", key);
                using var reply = await client.SendAsync(request, ct);
                Check(reply);
                cachedToken = (await reply.Content.ReadAsStringAsync(ct)).Trim().Trim('"');
                cachedSecret = protectedKey;
                tokenUntil = DateTime.UtcNow.AddHours(23);
            }
            try
            {
                return await Read(client, baseUrl + path, cachedToken, ct);
            }
            catch (SourceProblem p) when (p.Authentication && attempt == 0)
            {
                cachedToken = null;
            }
        }
    }

    static void Check(HttpResponseMessage reply)
    {
        if (reply.IsSuccessStatusCode)
            return;
        if (reply.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new SourceProblem("Credential rejected. Reconnect the source.", true);
        var retry = reply.Headers.RetryAfter;
        throw new SourceProblem(
            "Source returned HTTP " + (int)reply.StatusCode,
            false,
            retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow)
        );
    }

    static async Task<JsonElement> Read(
        HttpClient client,
        string url,
        string token,
        CancellationToken ct
    )
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var reply = await client.SendAsync(request, ct);
        Check(reply);
        if (reply.StatusCode == HttpStatusCode.NoContent)
            return JsonSerializer.SerializeToElement<object?>(null);
        return JsonSerializer.Deserialize<JsonElement>(await reply.Content.ReadAsStringAsync(ct));
    }

    static bool Empty(JsonElement data) =>
        data.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
        || data.ValueKind == JsonValueKind.Array && data.GetArrayLength() == 0;

    internal static Batch ParseHome(JsonElement data, SourceRow source, DateTime? from = null, DateTime? until = null)
    {
        var points = new List<Point>();
        var raw = new List<object>();
        if (!Empty(data))
            foreach (var group in data.EnumerateArray())
            foreach (var row in group.EnumerateArray())
            {
                if (row.String("entity_id") != source.Entity)
                    continue;
                var at = row.Instant("last_updated") ?? row.Instant("last_changed");
                if (at == null)
                    throw new SourceProblem("Home Assistant returned a state without a timestamp.");
                if (at < from || at >= until) continue;
                var (state, unit) = HomeFields.Reading(row, source.Attribute, source.UnitAttribute, source.FixedUnit);
                var numeric =
                    double.TryParse(
                        state,
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out var number
                    ) && double.IsFinite(number);
                if (source.Attribute != null)
                    raw.Add(new { entity_id = source.Entity, attribute = source.Attribute, state, at, unit });
                else raw.Add(
                    new
                    {
                        entity_id = source.Entity,
                        state,
                        at,
                        unit,
                    }
                );
                points.Add(new("environment", at.Value, numeric ? number : null, state, unit));
            }
        return new("history", JsonSerializer.SerializeToElement(raw), points);
    }

    internal static Batch ParseSleep(JsonElement data, DateTime midnight)
    {
        if (Empty(data))
            return new("sleep", data, []);
        var dto = data.Child("dailySleepDTO");
        if (dto.ValueKind != JsonValueKind.Object)
            dto = data;
        if (
            dto.Child("calendarDate").ValueKind == JsonValueKind.Undefined
            && dto.Number("sleepTimeSeconds") == null
        )
            throw new SourceProblem("Unknown sleep schema. Check the parser.");
        var night = new Night(
            dto.Instant("sleepStartTimestampGMT"),
            dto.Instant("sleepEndTimestampGMT"),
            (int?)dto.Number("sleepTimeSeconds"),
            dto.Child("sleepScores").Child("overall").Number("value")
        );
        var points = new List<Point>();
        foreach (
            var name in new[]
            {
                "deepSleepSeconds",
                "lightSleepSeconds",
                "remSleepSeconds",
                "awakeSleepSeconds",
                "unmeasurableSleepSeconds",
            }
        )
            if (dto.Number(name) is double value && value >= 0)
                points.Add(new(name, midnight, value, null, "s"));
        if (dto.Number("averageRespirationValue") is double breaths && double.IsFinite(breaths) && breaths > 0)
            points.Add(new("sleep.respiration", midnight, breaths, null, "/min"));
        return new("sleep", data, points, night);
    }

    internal static Batch ParseHrv(JsonElement data, DateTime midnight)
    {
        var points = new List<Point>();
        if (!Empty(data))
        {
            var summary = data.Child("hrvSummary");
            var readings = data.Child("hrvReadings");
            if (
                summary.ValueKind == JsonValueKind.Undefined
                && readings.ValueKind == JsonValueKind.Undefined
            )
                throw new SourceProblem("Unknown HRV schema. Check the parser.");
            if (summary.Number("lastNightAvg") is double avg && avg > 0)
                points.Add(new("hrv.night", midnight, avg, null, "ms"));
            if (readings.ValueKind == JsonValueKind.Array)
                foreach (var row in readings.EnumerateArray())
                    if (
                        row.Instant("readingTimeGMT") is DateTime at
                        && row.Number("hrvValue") is double value
                        && value > 0
                    )
                        points.Add(new("hrv.sample", at, value, null, "ms"));
        }
        return new("hrv", data, points);
    }

    internal static Batch ParseSummary(JsonElement data, DateTime midnight)
    {
        var points = new List<Point>();
        foreach (
            var (metric, unit) in new[]
            {
                ("totalSteps", "steps"),
                ("totalKilocalories", "kcal"),
                ("activeKilocalories", "kcal"),
                ("bmrKilocalories", "kcal"),
                ("averageStressLevel", "score"),
                ("bodyBatteryHighestValue", "score"),
                ("bodyBatteryLowestValue", "score"),
                ("avgWakingRespirationValue", "/min"),
                ("averageSpo2", "%"),
            }
        )
            if (data.Number(metric) is double value && value >= 0)
                points.Add(new(metric, midnight, value, null, unit));
        return new("daily-summary", data, points);
    }

    internal static Batch ParseHeart(JsonElement data, DateTime midnight)
    {
        var points = new List<Point>();
        if (!Empty(data))
        {
            if (
                data.Child("restingHeartRate").ValueKind == JsonValueKind.Undefined
                && data.Child("heartRateValues").ValueKind == JsonValueKind.Undefined
            )
                throw new SourceProblem("Unknown heart rate schema. Check the parser.");
            if (data.Number("restingHeartRate") is double value && value > 0)
                points.Add(new("heart.rest", midnight, value, null, "bpm"));
            var samples = data.Child("heartRateValues");
            if (samples.ValueKind == JsonValueKind.Array)
                foreach (var pair in samples.EnumerateArray())
                    if (
                        pair.ValueKind == JsonValueKind.Array
                        && pair.GetArrayLength() >= 2
                        && pair[0].TryGetInt64(out var ms)
                        && pair[1].ValueKind == JsonValueKind.Number
                        && pair[1].TryGetDouble(out var bpm)
                        && bpm > 0
                    )
                        points.Add(
                            new(
                                "heart.sample",
                                DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime,
                                bpm,
                                null,
                                "bpm"
                            )
                        );
        }
        return new("heart", data, points);
    }
}
