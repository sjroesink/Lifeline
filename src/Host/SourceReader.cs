using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;

namespace Life;

record Point(string Metric, DateTime At, double? Value, string? State, string Unit);

record Night(DateTime? Start, DateTime? End, int? Seconds, double? Score);

record Batch(string Dataset, JsonElement Raw, List<Point> Points, Night? Night = null);
record HomeProbeBatch(string Status, IReadOnlyList<Point> Points);
enum GarminRecoveryDataset { Sleep, Hrv, Heart }

sealed class SourceProblem(string message, bool auth = false, TimeSpan? delay = null, HttpStatusCode? status = null)
    : Exception(message)
{
    public bool Authentication { get; } = auth;
    public TimeSpan? RetryDelay { get; } = delay;
    public HttpStatusCode? Status { get; } = status;
}

sealed class SourceReader(
    IHttpClientFactory factory,
    IDataProtectionProvider keys,
    TimeZoneInfo zone
)
{
    internal const string GarminBaseUrl = "https://personal.connectapi.garmin.com";
    sealed record GarminToken(string BaseUrl, string Secret, string Value, DateTime Until);
    GarminToken? garminToken;
    readonly SemaphoreSlim tokenGate = new(1, 1);

    public async Task<List<Batch>> Fetch(SourceRow source, DateOnly day, CancellationToken ct,
        IReadOnlyList<HomeEntityPeriod>? earlierEntities = null)
    {
        using var client = factory.CreateClient("sources");
        if (source.Kind is "weather" or "air")
            return [await Weather.Read(source, day, client, zone, ct)];
        var midnight = Database.Midnight(day, zone);
        if (source.Kind == "ha")
        {
            if (source.Secret.Length == 0) throw new SourceProblem("Save the Home Assistant access token first.", auth: true);
            var key = keys.CreateProtector("source-credentials").Unprotect(source.Secret);
            var end = Database.Midnight(day.AddDays(1), zone);
            var batches = new List<Batch>();
            foreach (var window in HomeWindows(source, midnight, end, earlierEntities ?? []))
            {
                var history = await ReadHomeHistory(client, window, key, earlierEntities is { Count: > 0 }, ct);
                batches.Add(history);
                if (history.Points.Count == 0 && window.End < DateTime.UtcNow)
                    batches.Add(await ReadHomeRecorder(window, key, ct));
            }
            return batches;
        }
        if (source.Kind == "garmin-extra")
        {
            var date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            Task<JsonElement> Get(string path) => Garmin(client, source.BaseUrl, source.Secret, path, ct);
            return [await GarminExtra.Read(source.Entity, date, midnight, Get)];
        }
        return
        [
            await FetchGarminRecovery(client, source, day, GarminRecoveryDataset.Sleep, ct),
            await FetchGarminRecovery(client, source, day, GarminRecoveryDataset.Hrv, ct),
            await FetchGarminRecovery(client, source, day, GarminRecoveryDataset.Heart, ct),
        ];
    }

    internal async Task<Batch> FetchGarminRecovery(HttpClient client, SourceRow source, DateOnly day,
        GarminRecoveryDataset dataset, CancellationToken ct)
    {
        var date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var midnight = Database.Midnight(day, zone);
        Task<JsonElement> Get(string path) => Garmin(client, source.BaseUrl, source.Secret, path, ct);
        return dataset switch
        {
            GarminRecoveryDataset.Sleep => ParseSleep(await Get("/sleep-service/sleep/dailySleep?date=" + date), midnight),
            GarminRecoveryDataset.Hrv => ParseHrv(await Get("/hrv-service/hrv/" + date), midnight),
            GarminRecoveryDataset.Heart => ParseHeart(await Get("/wellness-service/wellness/dailyHeartRate?date=" + date), midnight),
            _ => throw new ArgumentOutOfRangeException(nameof(dataset)),
        };
    }

    internal static double? GarminRecoveryValue(Batch batch, string metric)
    {
        double? value = metric switch
        {
            "sleep" => batch.Night?.Seconds,
            "score" => batch.Night?.Score,
            "hrv" => batch.Points.SingleOrDefault(p => p.Metric == "hrv.night")?.Value,
            "rest" => batch.Points.SingleOrDefault(p => p.Metric == "heart.rest")?.Value,
            _ => throw new ArgumentOutOfRangeException(nameof(metric)),
        };
        return value is double number && double.IsFinite(number) ? number : null;
    }

    record HomeWindow(SourceRow Source, DateTime Start, DateTime End);

    static IEnumerable<HomeWindow> HomeWindows(SourceRow source, DateTime start, DateTime end,
        IReadOnlyList<HomeEntityPeriod> earlierEntities)
    {
        foreach (var period in earlierEntities)
        {
            if (period.Until <= start) continue;
            var until = period.Until < end ? period.Until : end;
            yield return new(source with { Entity = period.Entity }, start, until);
            start = until;
            if (start == end) yield break;
        }
        if (start < end) yield return new(source, start, end);
    }

    static async Task<Batch> ReadHomeHistory(HttpClient client, HomeWindow window, string key, bool bounded, CancellationToken ct)
    {
        var (source, from, until) = window;
        var path = "/api/history/period/" + Uri.EscapeDataString(from.ToString("O"))
            + "?filter_entity_id=" + Uri.EscapeDataString(source.Entity)
            + "&end_time=" + Uri.EscapeDataString(until.ToString("O"))
            + "&significant_changes_only=0";
        var data = await Read(client, source.BaseUrl + path, key, ct);
        return ParseHome(data, source, bounded ? from : null, bounded ? until : null);
    }

    static Task<Batch> ReadHomeRecorder(HomeWindow window, string key, CancellationToken ct) =>
        // Recorder statistics describe the main state, even for an entity with numeric attributes.
        window.Source.Attribute != null
            ? Task.FromResult(new Batch("hourly-unsupported", JsonSerializer.SerializeToElement(Array.Empty<object>()), []))
            : HomeStatistics.Read(window.Source, key, window.Start, window.End, ct);

    internal async Task<(HomeProbeBatch History, HomeProbeBatch Recorder)> CompareHome(SourceRow source,
        DateTime start, DateTime end, IReadOnlyList<HomeEntityPeriod> earlierEntities, CancellationToken ct)
    {
        var disconnected = new HomeProbeBatch("credentialUnavailable", []);
        if (string.IsNullOrEmpty(source.Secret)) return (disconnected, disconnected);
        string key;
        try { key = keys.CreateProtector("source-credentials").Unprotect(source.Secret); }
        catch (CryptographicException) { return (disconnected, disconnected); }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(35));
        using var client = factory.CreateClient("sources");
        var windows = HomeWindows(source, start, end, earlierEntities).ToArray();
        var history = ReadAll(window => ReadHomeHistory(client, window, key, true, limit.Token));
        var recorder = ReadAll(window => ReadHomeRecorder(window, key, limit.Token));
        await Task.WhenAll(history, recorder);
        return (await history, await recorder);

        async Task<HomeProbeBatch> ReadAll(Func<HomeWindow, Task<Batch>> read)
        {
            var points = new List<Point>();
            var unsupported = 0;
            try
            {
                foreach (var window in windows)
                {
                    var batch = await read(window);
                    if (batch.Dataset == "hourly-unsupported") unsupported++;
                    else points.AddRange(batch.Points);
                }
                if (unsupported != 0) return new(unsupported == windows.Length ? "unsupported" : "partial", points);
                return new(points.Count == 0 ? "empty" : "available", points);
            }
            catch (SourceProblem problem) when (problem.Authentication) { return new("authentication", []); }
            catch (Exception problem) when (problem is SourceProblem or HttpRequestException or WebSocketException or JsonException or
                InvalidOperationException or IOException || problem is OperationCanceledException && !ct.IsCancellationRequested)
            {
                return new("unavailable", []);
            }
        }
    }

    internal async Task<JsonElement> Garmin(HttpClient client, string baseUrl, string protectedKey, string path, CancellationToken ct)
    {
        var token = await GetGarminToken(client, baseUrl, protectedKey, null, ct);
        try
        {
            return await Read(client, baseUrl + path, token.Value, ct);
        }
        catch (SourceProblem problem) when (problem.Authentication)
        {
            token = await GetGarminToken(client, baseUrl, protectedKey, token, ct);
            return await Read(client, baseUrl + path, token.Value, ct);
        }
    }

    async Task<GarminToken> GetGarminToken(HttpClient client, string baseUrl, string protectedKey, GarminToken? rejected, CancellationToken ct)
    {
        await tokenGate.WaitAsync(ct);
        try
        {
            if (garminToken is { } cached && cached.BaseUrl == baseUrl && cached.Secret == protectedKey &&
                cached.Until > DateTime.UtcNow && !ReferenceEquals(cached, rejected))
                return cached;
            if (rejected != null && ReferenceEquals(garminToken, rejected)) garminToken = null;

            var key = keys.CreateProtector("source-credentials").Unprotect(protectedKey);
            using var request = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/personalapitoken-service/personal-api/personal-api-key/token");
            request.Headers.Authorization = new AuthenticationHeaderValue("ApiKey", key);
            using var reply = await client.SendAsync(request, ct);
            Check(reply);
            var token = (await reply.Content.ReadAsStringAsync(ct)).Trim().Trim('"');
            garminToken = new(baseUrl, protectedKey, token, DateTime.UtcNow.AddHours(23));
            return garminToken;
        }
        finally { tokenGate.Release(); }
    }

    static void Check(HttpResponseMessage reply)
    {
        if (reply.IsSuccessStatusCode)
            return;
        if (reply.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new SourceProblem("Credential rejected. Reconnect the source.", true, status: reply.StatusCode);
        var retry = reply.Headers.RetryAfter;
        throw new SourceProblem(
            "Source returned HTTP " + (int)reply.StatusCode,
            false,
            retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow),
            reply.StatusCode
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
