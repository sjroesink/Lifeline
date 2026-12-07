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
        await CheckRecoveryContext(api, sql, garmin, other);
        await CheckExactSeries(api, sql, other, garmin);
        Console.WriteLine(
            "OK aggregate anomaly counts across a clock change, both tails, source switches, missing days and zero dispersion"
        );
    }

    static async Task CheckRecoveryContext(HttpClient api, NpgsqlConnection sql, Guid garmin, Guid other)
    {
        await sql.ExecuteAsync("""
            UPDATE points SET source_id=@other
            WHERE source_id=@garmin AND day IN ('2011-03-26','2011-03-27') AND dataset='daily' AND metric='heart.rest';
            """, new { garmin, other });
        var detailed = await api.GetFromJsonAsync<JsonElement>("analyses/anomalies/days?end=2011-03-29&days=1&metric=rest");
        var flagged = detailed.GetProperty("flagged");
        if (flagged.GetArrayLength() != 1)
            throw new Exception("The recovery fixture must retain one flagged day after the source change.");
        var flag = flagged[0];
        var change = flag.GetProperty("context").GetProperty("sourceChange");
        var previousLabel = await sql.QuerySingleAsync<string>("SELECT label FROM sources WHERE id=@other", new { other });
        if (change.GetProperty("previousDay").GetString() != "2011-03-27"
            || change.GetProperty("nextDay").GetString() != "2011-03-28"
            || change.GetProperty("previousLabel").GetString() != previousLabel
            || change.GetProperty("nextLabel").GetString() != flag.GetProperty("label").GetString()
            || flag.GetProperty("references").EnumerateArray().Any(reference => reference.GetProperty("day").GetString() == "2011-03-27"))
            throw new Exception("An observed source switch should identify both dated measurements without mixing reference sources.");
    }

    static async Task CheckExactSeries(HttpClient api, NpgsqlConnection sql, Guid source, Guid other)
    {
        await sql.ExecuteAsync("""
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT @source,'history',day,'fixture.temperature',day::timestamp AT TIME ZONE 'UTC',20+i%3,'°C'
                FROM (SELECT i,date '2017-03-01'+i AS day FROM generate_series(0,27) i) dates;
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,state,unit) VALUES
                (@source,'history','2017-03-29','fixture.temperature','2017-03-29T04:00Z',30,NULL,'°C'),
                (@source,'history','2017-03-29','fixture.temperature','2017-03-29T05:00Z',32,NULL,'°C'),
                (@source,'history','2017-03-29','fixture.temperature','2017-03-29T06:00Z',31,NULL,'°C'),
                (@source,'history','2017-03-29','fixture.temperature','2017-03-29T07:00Z',999,NULL,'°F'),
                (@source,'hourly','2017-03-29','fixture.temperature','2017-03-29T04:00Z',999,NULL,'°C'),
                (@other,'history','2017-03-29','fixture.temperature','2017-03-29T04:00Z',999,NULL,'°C'),
                (@source,'history','2017-03-30','fixture.temperature','2017-03-30T04:00Z',10,NULL,'°C'),
                (@source,'history','2017-03-31','fixture.temperature','2017-03-31T04:00Z',NULL,'unknown','°C'),
                (@source,'history','2017-03-31','fixture.temperature','2017-03-31T05:00Z','Infinity',NULL,'°C'),
                (@source,'history','2017-04-01','fixture.temperature','2017-04-01T04:00Z',100,NULL,'°C'),
                (@source,'history','2017-04-02','fixture.temperature','2017-04-02T04:00Z',21,NULL,'°C');
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT @source,'history',day,'fixture.unitless',day::timestamp AT TIME ZONE 'UTC',3,''
                FROM (SELECT date '2017-03-01'+i AS day FROM generate_series(0,28) i) dates;
            INSERT INTO excluded_days VALUES(@source,'2017-03-06'),(@source,'2017-04-01');
            """, new { source, other });
        var path = $"series/{source}/anomalies?dataset=history&metric=fixture.temperature&end=2017-04-02&days=5";
        var report = await api.GetFromJsonAsync<JsonElement>(path + "&unit=%C2%B0C");
        var summary = report.GetProperty("summary");
        var flags = report.GetProperty("flagged");
        var first = flags[0];
        var references = first.GetProperty("references").EnumerateArray().ToArray();
        if (summary.GetProperty("method").GetString() != "rolling-series-day-median-mad-v1"
            || summary.GetProperty("source").GetGuid() != source || summary.GetProperty("unit").GetString() != "°C"
            || new[] { "high", "low", "missing", "excluded", "typical" }.Any(key => summary.GetProperty(key).GetInt32() != 1)
            || flags.GetArrayLength() != 2 || !first.GetProperty("high").GetBoolean() || flags[1].GetProperty("high").GetBoolean()
            || first.GetProperty("value").GetDouble() != 31 || first.GetProperty("median").GetDouble() != 21
            || first.GetProperty("mad").GetDouble() != 1 || references.Length != 27
            || references.Any(row => row.GetProperty("day").GetString() == "2017-03-06")
            || references[^1].GetProperty("day").GetString() != "2017-03-28")
            throw new Exception("Series anomalies must use one daily median and preceding non-erased days from the exact selected series.");

        var early = await api.GetFromJsonAsync<JsonElement>(path.Replace("2017-04-02&days=5", "2017-03-02&days=1") + "&unit=%C2%B0C");
        var constant = await api.GetFromJsonAsync<JsonElement>(path.Replace("fixture.temperature", "fixture.unitless")
            .Replace("2017-04-02&days=5", "2017-03-29&days=1") + "&unit=");
        if (early.GetProperty("summary").GetProperty("insufficient").GetInt32() != 1
            || constant.GetProperty("summary").GetProperty("zeroMad").GetInt32() != 1
            || (await api.GetAsync(path)).StatusCode != HttpStatusCode.BadRequest
            || (await api.GetAsync(path + "&unit=K")).StatusCode != HttpStatusCode.NotFound)
            throw new Exception("Short or constant references stay unclassified and exact unit selection is required.");
        await CheckSeriesContext(api, sql, source, path + "&unit=%C2%B0C", report);
        Console.WriteLine("OK exact series anomaly days, earlier references, date exclusions, finite day medians, unit filtering and zero dispersion");
    }

    static async Task CheckSeriesContext(HttpClient api, NpgsqlConnection sql, Guid source, string path, JsonElement before)
    {
        await sql.ExecuteAsync("""
            INSERT INTO home_entity_periods(source_id,until_at,entity) VALUES
                (@source,'2017-02-26T05:30Z','sensor.fixture_earlier'),
                (@source,'2017-03-24T05:30Z','sensor.fixture_previous'),
                (@source,'2017-04-04T05:30Z','sensor.fixture_next');
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            SELECT gen_random_uuid(),'journal.illness',1,at,at,zone,
                jsonb_build_object('last_day',last_day,'note','Fixture private notes'), 'fixture-anomaly-context'
            FROM (VALUES
                ('2017-03-06T09:00Z'::timestamptz,'Europe/Amsterdam','2017-03-06'),
                ('2017-03-27T23:30Z'::timestamptz,'America/New_York','2017-03-27'),
                ('2017-03-29T08:30Z'::timestamptz,'Europe/Amsterdam','2017-03-29')
            ) periods(at,zone,last_day);
            """, new { source });
        var after = await api.GetFromJsonAsync<JsonElement>(path);
        var first = after.GetProperty("flagged")[0];
        var context = first.GetProperty("context");
        var mapping = context.GetProperty("mappingChange");
        if (!context.GetProperty("illnessOnDay").GetBoolean()
            || !context.GetProperty("illnessReferenceDays").EnumerateArray().Select(day => day.GetString()).SequenceEqual(["2017-03-28"])
            || mapping.GetProperty("day").GetString() != "2017-03-24"
            || mapping.GetProperty("effectiveAt").GetDateTimeOffset() != DateTimeOffset.Parse("2017-03-24T05:30Z")
            || mapping.GetProperty("previousEntity").GetString() != "sensor.fixture_previous"
            || mapping.GetProperty("nextEntity").GetString() != "sensor.fixture_next"
            || first.GetProperty("references").GetRawText() != before.GetProperty("flagged")[0].GetProperty("references").GetRawText()
            || after.GetProperty("summary").GetRawText() != before.GetProperty("summary").GetRawText()
            || after.GetRawText().Contains("Fixture private notes"))
            throw new Exception("Anomaly context must use the report calendar, retained references and the latest effective mapping without changing statistics.");

        await sql.ExecuteAsync("UPDATE entries SET deleted=true WHERE original_hash='fixture-anomaly-context'");
        var erased = await api.GetFromJsonAsync<JsonElement>(path);
        var erasedContext = erased.GetProperty("flagged")[0].GetProperty("context");
        if (erasedContext.GetProperty("illnessOnDay").GetBoolean() || erasedContext.GetProperty("illnessReferenceDays").GetArrayLength() > 0)
            throw new Exception("Erased illness entries must disappear from anomaly context.");
        Console.WriteLine("OK contextual illness dates, effective sensor remapping, note privacy and erasure alongside unchanged anomaly counts");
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
