using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Npgsql;

static class AnomalyChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql, Guid garmin, Guid other)
    {
        await sql.ExecuteAsync(
            """
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT @garmin,'daily',d,'heart.rest',d::timestamp AT TIME ZONE 'UTC',
              CASE i WHEN 28 THEN 85 WHEN 29 THEN 40 WHEN 30 THEN 60 ELSE 59+2*(i%2) END,'bpm'
            FROM (SELECT i,date '2011-03-01'+i d FROM generate_series(0,31) i) dates;
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit) VALUES
              (@other,'daily','2011-04-01','heart.rest','2011-04-01T04:30:00Z',61,'bpm'),
              (@other,'daily','2011-04-03','heart.rest','2011-04-03T04:30:00Z',77,'bpm');
            INSERT INTO nights(source_id,day,seconds) SELECT @garmin,date '2011-03-01'+i,24000 FROM generate_series(0,33) i;
            """,
            new { garmin, other }
        );
        const string range = "analyses/anomalies?end=2011-04-03&days=6&metric=";
        var result = await api.GetFromJsonAsync<JsonElement>(range + "rest");
        var allowed = new HashSet<string>
        {
            "method",
            "metric",
            "zone",
            "from",
            "end",
            "days",
            "lookback",
            "minimumReference",
            "threshold",
            "high",
            "low",
            "typical",
            "missing",
            "insufficient",
            "zeroMad",
        };
        if (
            !allowed.SetEquals(result.EnumerateObject().Select(p => p.Name))
            || result.GetProperty("high").GetInt32() != 1
            || result.GetProperty("low").GetInt32() != 1
            || result.GetProperty("typical").GetInt32() != 1
            || result.GetProperty("missing").GetInt32() != 2
            || result.GetProperty("insufficient").GetInt32() != 1
            || result.GetProperty("zeroMad").GetInt32() != 0
        )
            throw new Exception(
                "Daily anomaly counts must exclude missing, ambiguous and differently sourced references."
            );
        var sleep = await api.GetFromJsonAsync<JsonElement>(range + "sleep");
        if (
            sleep.GetProperty("zeroMad").GetInt32() != 6
            || (await api.GetAsync(range + "unknown")).StatusCode != HttpStatusCode.BadRequest
        )
            throw new Exception(
                "A flat reference has no standardized score and unknown metrics are rejected."
            );
        var detailed = await api.GetFromJsonAsync<JsonElement>(range.Replace("anomalies?", "anomalies/days?") + "rest");
        var flags = detailed.GetProperty("flagged");
        var first = flags[0];
        var reference = first.GetProperty("references");
        if (detailed.GetProperty("summary").GetRawText() != result.GetRawText()
            || detailed.GetProperty("unit").GetString() != "bpm" || flags.GetArrayLength() != 2
            || first.GetProperty("source").GetGuid() != garmin || !first.GetProperty("high").GetBoolean()
            || first.GetProperty("day").GetString() != "2011-03-29" || first.GetProperty("value").GetDouble() != 85
            || first.GetProperty("median").GetDouble() != 60 || first.GetProperty("mad").GetDouble() != 1
            || reference.GetArrayLength() != 28 || reference[0].GetProperty("day").GetString() != "2011-03-01"
            || reference[27].GetProperty("day").GetString() != "2011-03-28"
            || reference[27].GetProperty("value").GetDouble() != 61 || flags[1].GetProperty("high").GetBoolean())
            throw new Exception("Flagged days must reproduce the aggregate and expose the exact preceding reference dates and values.");
        await sql.ExecuteAsync("INSERT INTO excluded_days VALUES(@garmin,'2011-03-11'),(@garmin,'2011-03-12')", new { garmin });
        var revised = await api.GetFromJsonAsync<JsonElement>("analyses/anomalies/days?end=2011-03-29&days=1&metric=rest");
        var refs = revised.GetProperty("flagged")[0].GetProperty("references").EnumerateArray().ToArray();
        if (refs.Length != 26 || refs.Any(r => r.GetProperty("day").GetString() is "2011-03-11" or "2011-03-12"))
            throw new Exception("An excluded reference day must disappear from the calculation and drill-down.");
        await CheckDailyBaseline(api, garmin, other, revised);
        Console.WriteLine(
            "OK aggregate anomaly counts across a clock change, both tails, source switches, missing days and zero dispersion"
        );
    }

    static async Task CheckDailyBaseline(HttpClient api, Guid first, Guid second, JsonElement anomalyReport)
    {
        Task<JsonElement> Baseline(string day, string metric = "rest", Guid? source = null) =>
            api.GetFromJsonAsync<JsonElement>($"analyses/baseline?day={day}&metric={metric}" +
                (source.HasValue ? $"&source={source}" : ""));

        var flagged = anomalyReport.GetProperty("flagged")[0];
        var baseline = await Baseline("2011-03-29");
        if (baseline.GetProperty("references").GetRawText() != flagged.GetProperty("references").GetRawText()
            || baseline.GetProperty("median").GetDouble() != flagged.GetProperty("median").GetDouble()
            || baseline.GetProperty("mad").GetDouble() != flagged.GetProperty("mad").GetDouble()
            || baseline.GetProperty("value").GetDouble() != 85 || baseline.GetProperty("source").GetGuid() != first
            || Math.Abs(baseline.GetProperty("robustZ").GetDouble() - .67448975 * 25) > 1e-8)
            throw new Exception("Daily baselines and flagged days must use identical reference readings, median and dispersion.");

        var switched = await Baseline("2011-04-03");
        var ambiguous = await Baseline("2011-04-01");
        var chosen = await Baseline("2011-04-01", source: second);
        var absent = await Baseline("2011-04-03", source: Guid.NewGuid());
        if (switched.GetProperty("count").GetInt32() != 0 || switched.GetProperty("median").ValueKind != JsonValueKind.Null
            || switched.GetProperty("value").GetDouble() != 77 || switched.GetProperty("sources").GetArrayLength() != 2
            || ambiguous.GetProperty("source").ValueKind != JsonValueKind.Null || ambiguous.GetProperty("value").ValueKind != JsonValueKind.Null
            || chosen.GetProperty("value").GetDouble() != 61 || absent.GetProperty("count").GetInt32() != 0
            || absent.GetProperty("value").ValueKind != JsonValueKind.Null)
            throw new Exception("A switched or explicitly selected device must never inherit values from another source.");
        var overlapping = await Baseline("2011-04-03", source: second);
        if (overlapping.GetProperty("count").GetInt32() != 1 || overlapping.GetProperty("references")[0].GetProperty("day").GetString() != "2011-04-01")
            throw new Exception("Explicit source selection must recover unambiguous readings from that source on overlapping days.");
        var sleep = await Baseline("2011-03-29", "sleep");
        if (sleep.GetProperty("unit").GetString() != "s" || sleep.GetProperty("median").GetDouble() != 24000
            || sleep.GetProperty("mad").GetDouble() != 0 || sleep.GetProperty("robustZ").ValueKind != JsonValueKind.Null)
            throw new Exception("The baseline API must preserve seconds and leave a constant reference unscored.");
    }
}
