using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Life;
using Npgsql;

static class GarminRecoveryCoverageChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql, Guid id, Guid other)
    {
        var historyPath = $"connections/{id}/coverage/garmin-recovery/history";
        async Task<Dictionary<string, GarminRecoveryCoverage.MetricHistory>> History() =>
            (await api.GetFromJsonAsync<GarminRecoveryCoverage.MetricHistory[]>(historyPath))!.ToDictionary(m => m.Metric);
        var before = await History();
        await sql.ExecuteAsync(
            """
            INSERT INTO nights(source_id,day,seconds,score) VALUES
                (@id,'2008-03-28',21640,null),(@id,'2008-03-29',null,0),(@id,'2008-03-31',120,12),(@other,'2008-04-02',999,99);
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit) VALUES
                (@id,'hrv','2008-03-28','hrv.sample','2008-03-28T01:00Z',18,'ms'),
                (@id,'heart','2008-03-28','heart.rest','2008-03-28T00:00Z',62,'bpm'),
                (@id,'hrv','2008-03-29','hrv.night','2008-03-29T00:00Z',50,'ms'),
                (@id,'hrv','2008-03-30','hrv.night','2008-03-30T00:00Z',10,'ms'),
                (@id,'hrv','2008-03-30','hrv.night','2008-03-30T01:00Z',20,'ms'),
                (@id,'heart','2008-04-01','heart.rest','2008-04-01T00:00Z',55,'Hz'),
                (@other,'hrv','2008-04-02','hrv.night','2008-04-02T00:00Z',44,'ms');
            INSERT INTO source_windows(source_id,dataset,day,record_count) VALUES
                (@id,'sleep','2008-03-28',1),(@id,'hrv','2008-03-28',1),(@id,'heart','2008-03-28',1),
                (@id,'hrv','2008-03-29',0),(@id,'hrv','2008-03-30',2),(@id,'sleep','2008-03-31',1),
                (@id,'heart','2008-04-01',1);
            INSERT INTO excluded_days VALUES(@id,'2008-03-31');
            INSERT INTO sync_jobs(source_id,day,last_error) VALUES(@id,'2008-03-31','Fixture detail'),(@id,'2008-04-02','Fixture detail');
            """,
            new { id, other }
        );
        const string query = "/coverage/garmin-recovery?from=2008-03-28&to=2008-04-02";
        var report = await api.GetFromJsonAsync<JsonElement>("connections/" + id + query);
        var days = report
            .GetProperty("days")
            .EnumerateArray()
            .ToDictionary(row => row.GetProperty("day").GetString()!);
        void Reading(string day, string metric, string status, double? value)
        {
            var actual = days[day].GetProperty("metrics").GetProperty(metric);
            if (
                actual.GetProperty("status").GetString() != status
                || actual.GetProperty("value").Deserialize<double?>() != value
            )
                throw new Exception($"Unexpected recovery coverage for {metric} on {day}.");
        }
        Reading("2008-03-28", "sleep", "available", 21640);
        Reading("2008-03-28", "score", "missing", null);
        Reading("2008-03-28", "hrv", "missing", null);
        Reading("2008-03-28", "rest", "available", 62);
        Reading("2008-03-29", "score", "retained", 0);
        Reading("2008-03-29", "hrv", "retained", 50);
        Reading("2008-03-30", "hrv", "ambiguous", null);
        Reading("2008-03-31", "sleep", "excluded", null);
        Reading("2008-04-01", "rest", "missing", null);
        Reading("2008-04-02", "hrv", "unimported", null);
        async Task<JsonElement> DaySource(string day) =>
            (await api.GetFromJsonAsync<JsonElement>("days/" + day)).GetProperty("hrvSource");
        if ((await DaySource("2008-03-28")).GetProperty("id").GetGuid() != id
            || (await DaySource("2008-03-29")).ValueKind != JsonValueKind.Null
            || (await DaySource("2008-04-03")).GetProperty("kind").GetString() != "garmin")
            throw new Exception("Missing nightly HRV must point to the selected source or the configured recovery feed on an empty day.");
        var after = await History();
        foreach (var (metric, day) in new[] { ("sleep", 28), ("score", 29), ("hrv", 29), ("rest", 28) })
        {
            var observed = new DateOnly(2008, 3, day);
            var previous = before[metric];
            var expectedFirst = previous.FirstDay < observed ? previous.FirstDay : observed;
            var expectedLast = previous.LastDay > observed ? previous.LastDay : observed;
            if (after[metric] != new GarminRecoveryCoverage.MetricHistory(metric, expectedFirst, expectedLast, previous.MeasuredDays + 1))
                throw new Exception("Recovery history must count retained unambiguous days and ignore exclusions, incompatible readings and other sources.");
        }
        if (after.Count != 4 || (await api.GetAsync($"connections/{other}/coverage/garmin-recovery/history")).StatusCode != HttpStatusCode.NotFound)
            throw new Exception("Recovery history belongs to the selected Garmin recovery source.");
        using var excludedComparison = await api.PostAsJsonAsync($"connections/{id}/coverage/garmin-recovery/compare",
            new { day = "2008-03-31" });
        using var wrongSourceComparison = await api.PostAsJsonAsync($"connections/{other}/coverage/garmin-recovery/compare",
            new { day = "2008-03-31" });
        using var invalidComparison = await api.PostAsJsonAsync($"connections/{id}/coverage/garmin-recovery/compare", new { });
        var excluded = await excludedComparison.Content.ReadFromJsonAsync<GarminRecoveryComparisonReport>();
        if (!excludedComparison.IsSuccessStatusCode || excluded is not { Excluded: true, Metrics.Length: 0 }
            || wrongSourceComparison.StatusCode != HttpStatusCode.NotFound || invalidComparison.StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("Live recovery comparison requires a selected day and the matching Garmin source and respects erasure.");
        if (
            days.Count != 6
            || report
                .GetProperty("availableDays")
                .EnumerateObject()
                .Any(x => x.Value.GetInt32() != 1)
            || !days["2008-04-02"].GetProperty("retryFailed").GetBoolean()
            || days["2008-03-31"].GetProperty("retryFailed").GetBoolean()
            || days["2008-03-31"]
                .GetProperty("metrics")
                .EnumerateObject()
                .Any(x => x.Value.GetProperty("checkedAt").ValueKind != JsonValueKind.Null)
            || report.GetRawText().Contains("Fixture detail")
        )
            throw new Exception(
                "Recovery verification must respect calendar coverage, source identity and erasure."
            );
        if (
            (await api.GetAsync("connections/" + other + query)).StatusCode
                != HttpStatusCode.NotFound
            || (
                await api.GetAsync(
                    $"connections/{id}/coverage/garmin-recovery?from=2008-01-01&to=2009-01-01"
                )
            ).StatusCode != HttpStatusCode.BadRequest
        )
            throw new Exception(
                "Recovery verification requires a Garmin recovery source and a bounded period."
            );
        var aggregate = await api.GetFromJsonAsync<JsonElement>(
            $"connections/{id}/coverage/summary?from=2008-03-28&to=2008-04-02"
        );
        if (
            aggregate.TryGetProperty("availableDays", out _)
            || aggregate.GetProperty("days").ValueKind != JsonValueKind.Number
        )
            throw new Exception("Aggregate coverage must not expose individual health readings.");
        Console.WriteLine(
            "OK owner Garmin recovery verification distinguishes retained, absent, ambiguous, excluded and unimported daily values"
        );
    }
}
