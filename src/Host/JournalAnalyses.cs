using Dapper;
using Npgsql;

namespace Life;

static class JournalAnalyses
{
    record AlcoholNight(string Exposure, double? Hrv, double? Glasses);

    internal const string TimeOfDaySql = """
        CASE WHEN extract(hour FROM observed_at AT TIME ZONE @zone)<6 THEN 'night'
             WHEN extract(hour FROM observed_at AT TIME ZONE @zone)<12 THEN 'morning'
             WHEN extract(hour FROM observed_at AT TIME ZONE @zone)<18 THEN 'afternoon'
             ELSE 'evening' END
        """;

    internal static string TimeOfDay(string? band) => band switch
    {
        null => "all",
        "all" or "night" or "morning" or "afternoon" or "evening" => band,
        _ => throw new ArgumentException("Unknown time of day."),
    };

    internal static DateOnly RangeStart(DateOnly end, int days)
    {
        if (days is < 1 or > 366 || end.Year < 1990)
            throw new ArgumentException("Select between one and 366 calendar days.");
        return end.AddDays(1 - days);
    }

    internal static void Map(RouteGroupBuilder api)
    {
        api.MapPost("/analyses/threshold", ThresholdReport.Read)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8192))
            .Produces<ThresholdResult>().Produces(400).Produces(404)
            .WithDescription("Compare a day-level calculation for one numeric series or journal field against a user-supplied threshold.");
        api.MapGet("/analyses/meal-nutrition", MealNutrition.Read).Produces<MealNutritionReport>().Produces(400);
        api.MapGet("/analyses/coffee-energy", CoffeeEnergy.Read).Produces(400)
            .WithDescription("Compare reported energy by elapsed time since the latest recorded coffee. Returns group and day aggregates only.");
        api.MapGet(
            "/analyses/training-recovery",
            (
                DateOnly end,
                int days,
                string metric,
                NpgsqlDataSource db,
                TimeZoneInfo zone,
                CancellationToken ct
            ) => TrainingRecovery.Report(db, zone, RangeStart(end, days), end, metric, ct)
        );
        api.MapGet(
            "/analyses/food-headache",
            (DateOnly end, int days, int hours, NpgsqlDataSource db, TimeZoneInfo zone) =>
                FoodSymptom.Report(db, zone, RangeStart(end, days), end, hours)
        );
        api.MapGet("/analyses/food-symptom/names", FoodSymptom.Names).Produces<string[]>().Produces(400);
        api.MapPost("/analyses/food-symptom", FoodSymptom.NamedReport).Produces<FoodSymptomReport>().Produces(400);
        api.MapGet(
            "/analyses/rest-before-illness",
            async (DateOnly end, int days, NpgsqlDataSource db, TimeZoneInfo zone) =>
            {
                var from = RangeStart(end, days);
                await using var connection = await db.OpenConnectionAsync();
                var report = await connection.QuerySingleAsync<string>(
                    $"""
                    WITH periods AS (
                        SELECT (observed_at AT TIME ZONE @zone)::date onset,
                            {JournalPeriods.LastReportDay} AS last_day
                        FROM entries WHERE NOT deleted AND type='journal.illness' AND observed_at<@until
                    ), episodes AS (
                        SELECT onset,max(last_day) last_day FROM periods GROUP BY onset
                    ), candidates AS (
                        SELECT e.onset, EXISTS(SELECT FROM episodes p WHERE p.onset<e.onset AND p.last_day>=e.onset-35) has_prior_illness
                        FROM episodes e WHERE onset BETWEEN @from AND @end
                    ), readings AS (
                        SELECT day,(array_agg(source_id))[1] source,max(value) bpm FROM points
                        WHERE day BETWEEN @from::date-35 AND @end AND metric='heart.rest' AND unit='bpm'
                        GROUP BY day HAVING count(*)=1 AND count(value)=1
                    ), baselines AS (
                        SELECT c.onset,c.has_prior_illness, b.reference,b.source FROM candidates c
                        LEFT JOIN LATERAL (
                            SELECT percentile_cont(.5) WITHIN GROUP (ORDER BY bpm) reference,(array_agg(source))[1] source
                            FROM readings WHERE day BETWEEN c.onset-35 AND c.onset-8
                            HAVING count(*)>=14 AND count(DISTINCT source)=1
                        ) b ON true
                    ), eligible AS (
                        SELECT * FROM baselines WHERE NOT has_prior_illness AND reference IS NOT NULL
                    ), profile AS (
                        SELECT offset_day AS "offsetDay",count(r.bpm) n,
                            percentile_cont(.5) WITHIN GROUP (ORDER BY r.bpm) AS "medianBpm",
                            percentile_cont(.5) WITHIN GROUP (ORDER BY r.bpm-e.reference) AS "medianChange"
                        FROM generate_series(-7,0) offset_day LEFT JOIN eligible e ON true
                            LEFT JOIN readings r ON r.day=e.onset+offset_day AND r.source=e.source
                        GROUP BY offset_day
                    )
                    SELECT jsonb_build_object('from',@from::date,'end',@end::date,'zone',@zone::text,'unit','bpm',
                        'method','illness-onset-rest-v1','episodes',count(*),'overlap',count(*) FILTER(WHERE has_prior_illness),
                        'missingBaseline',count(*) FILTER(WHERE NOT has_prior_illness AND reference IS NULL),
                        'eligible',(SELECT count(*) FROM eligible),'days',(SELECT jsonb_agg(to_jsonb(profile) ORDER BY "offsetDay") FROM profile))::text
                    FROM baselines
                    """,
                    new
                    {
                        from,
                        end,
                        zone = zone.Id,
                        until = Database.Midnight(end.AddDays(1), zone),
                    }
                );
                return Results.Text(report, "application/json");
            }
        );
        api.MapGet(
            "/analyses/bedroom-temperature",
            async (
                Guid source,
                string outcome,
                DateOnly end,
                int days,
                NpgsqlDataSource db,
                TimeZoneInfo zone
            ) =>
            {
                var from = RangeStart(end, days);
                if (outcome is not ("score" or "minutes"))
                    throw new ArgumentException("Choose sleep score or sleep duration.");
                await using var c = await db.OpenConnectionAsync();
                if (
                    !await c.ExecuteScalarAsync<bool>(
                        "SELECT EXISTS(SELECT FROM sources WHERE id=@source AND kind='ha')",
                        new { source }
                    )
                )
                    return Results.NotFound();
                var json = await c.QuerySingleAsync<string>(
                    """
                    WITH candidates AS (
                        SELECT n.*,count(*) OVER(PARTITION BY day) candidates FROM effective_nights n WHERE day BETWEEN @from AND @end
                    ), per_night AS (
                        SELECT n.day,CASE WHEN @outcome='score' THEN n.score ELSE n.seconds/60.0 END value,
                            temperature,covered/extract(epoch FROM n.end_at-n.start_at) AS coverage
                        FROM candidates n CROSS JOIN LATERAL (
                            SELECT sum(CASE unit WHEN '°F' THEN (weighted_sum-32*covered_seconds)*5/9
                                ELSE weighted_sum END)/nullif(sum(covered_seconds),0) temperature, sum(covered_seconds) covered
                            FROM night_environment(n.start_at,n.end_at,@zone,@source) WHERE unit IN ('°C','°F')
                        ) sensor WHERE candidates=1 AND n.end_at>n.start_at
                    ), bins AS (
                        SELECT floor(temperature) AS "lowerC",count(*) AS nights,avg(value) mean,
                            percentile_cont(.25) WITHIN GROUP (ORDER BY value) q1,
                            percentile_cont(.5) WITHIN GROUP (ORDER BY value) median,
                            percentile_cont(.75) WITHIN GROUP (ORDER BY value) q3,avg(coverage) AS "meanCoverage"
                        FROM per_night WHERE value IS NOT NULL AND coverage>=0.8 GROUP BY floor(temperature)
                    ) SELECT jsonb_build_object('method','bedroom-temperature-sleep-v1','outcome',@outcome::text,
                        'unit',CASE WHEN @outcome='minutes' THEN 'min' ELSE 'score' END,'zone',@zone::text,
                        'from',@from::date,'end',@end::date,'source',@source::uuid,'minimumCoverage',0.8,
                        'missingNight',@days-count(*),'missingOutcome',count(*) FILTER(WHERE value IS NULL),
                        'insufficientCoverage',count(*) FILTER(WHERE value IS NOT NULL AND coalesce(coverage,0)<0.8),
                        'bins',coalesce((SELECT jsonb_agg(to_jsonb(bins) ORDER BY "lowerC") FROM bins),'[]'::jsonb))::text
                    FROM per_night
                    """,
                    new
                    {
                        source,
                        outcome,
                        end,
                        days,
                        from,
                        zone = zone.Id,
                    }
                );
                return Results.Text(json, "application/json");
            }
        );
        api.MapGet(
            "/analyses/alcohol-hrv",
            async (DateOnly end, int days, NpgsqlDataSource db, TimeZoneInfo zone) =>
            {
                var from = RangeStart(end, days);
                await using var c = await db.OpenConnectionAsync();
                var nights = (
                    await c.QueryAsync<AlcoholNight>(
                        """
                        WITH calendar AS (SELECT CAST(@from AS date)+i AS day FROM generate_series(0,@days-1) i),
                        candidates AS (
                            SELECT n.*,count(*) OVER(PARTITION BY day) AS candidates
                            FROM nights n WHERE day BETWEEN @from AND @end
                        )
                        SELECT CASE WHEN n.start_at IS NULL THEN 'unaligned'
                                WHEN drinks.glasses>0 THEN 'with'
                                WHEN NOT EXISTS (
                                    SELECT FROM generate_series((lo AT TIME ZONE @zone)::date::timestamp,
                                        ((n.start_at-interval '1 microsecond') AT TIME ZONE @zone)::date::timestamp,interval '1 day') checkday
                                    WHERE NOT EXISTS (SELECT FROM entries e WHERE NOT deleted AND type='complete'
                                        AND values_json->>'day'=to_char(checkday,'YYYY-MM-DD'))
                                ) THEN 'without' ELSE 'unknown' END AS exposure,
                            (SELECT CASE WHEN count(*)=1 THEN max(value) END FROM points p
                                WHERE p.source_id=n.source_id AND p.day=n.day AND p.metric='hrv.night'
                                    AND p.unit='ms' AND p.value>0) AS hrv, drinks.glasses
                        FROM calendar d
                        LEFT JOIN candidates n ON n.day=d.day AND n.candidates=1 AND n.end_at>n.start_at
                        LEFT JOIN nights previous ON previous.source_id=n.source_id AND previous.day=n.day-1
                        CROSS JOIN LATERAL (SELECT greatest(n.start_at-interval '24 hours',
                            CASE WHEN previous.start_at<previous.end_at AND previous.end_at<n.start_at THEN previous.end_at END) AS lo) bounds
                        CROSS JOIN LATERAL (
                            SELECT sum((values_json->>'glasses')::float8) AS glasses FROM entries
                            WHERE NOT deleted AND type='alcohol' AND observed_at>=lo AND observed_at<n.start_at
                                AND jsonb_typeof(values_json->'glasses')='number' AND (values_json->>'glasses')::numeric>0
                                AND values_json->'abv' IS DISTINCT FROM '0'::jsonb
                        ) drinks
                        """,
                        new
                        {
                            from,
                            end,
                            days,
                            zone = zone.Id,
                        }
                    )
                ).ToArray();
                var with = nights.Where(n => n.Exposure == "with" && n.Hrv.HasValue).ToArray();
                var without = nights
                    .Where(n => n.Exposure == "without" && n.Hrv.HasValue)
                    .ToArray();
                double? Median(IEnumerable<double?> values) =>
                    values.OfType<double>().ToArray() is { Length: > 0 } numbers
                        ? Statistics.Median(numbers)
                        : null;
                var exposedMedian = Median(with.Select(n => n.Hrv));
                var unexposedMedian = Median(without.Select(n => n.Hrv));
                return Results.Ok(
                    new
                    {
                        method = "alcohol-waking-window-hrv-v1",
                        from,
                        end,
                        zone = zone.Id,
                        exposed = with.Length,
                        unexposed = without.Length,
                        exposedMedian,
                        unexposedMedian,
                        medianLoggedGlasses = Median(with.Select(n => n.Glasses)),
                        differenceMs = with.Length >= 5 && without.Length >= 5
                            ? exposedMedian - unexposedMedian
                            : null,
                        missingNight = nights.Count(n => n.Exposure == "unaligned"),
                        missingHrv = nights.Count(n => n.Exposure != "unaligned" && n.Hrv == null),
                        unknownExposure = nights.Count(n =>
                            n.Exposure == "unknown" && n.Hrv.HasValue
                        ),
                    }
                );
            }
        );
        api.MapGet(
            "/analyses/energy-weekdays",
            (DateOnly end, int days, string? band, NpgsqlDataSource db, TimeZoneInfo zone) =>
            {
                var from = RangeStart(end, days);
                band = TimeOfDay(band);
                return Database.List(
                    db,
                    $"""
                    WITH measurements AS (
                        SELECT (observed_at AT TIME ZONE @zone)::date AS day, (values_json->>'score')::numeric score,
                            {TimeOfDaySql} AS band
                        FROM entries WHERE NOT deleted AND type='energy' AND jsonb_typeof(values_json->'score')='number'
                          AND observed_at >= CAST(@from AS timestamp) AT TIME ZONE @zone
                          AND observed_at < (CAST(@end AS date)+1)::timestamp AT TIME ZONE @zone
                    ), daily AS (
                        SELECT day,percentile_cont(.5) WITHIN GROUP (ORDER BY score) AS score,count(*) readings
                        FROM measurements WHERE (@band='all' OR band=@band) AND score BETWEEN 1 AND 5 GROUP BY day
                    ), calendar AS (
                        SELECT CAST(@from AS date)+i AS day FROM generate_series(0,@days-1) i
                    )
                    SELECT weekday, count(calendar.day) AS possible, count(daily.day) AS reported,
                           coalesce(sum(readings),0)::int AS readings,
                           percentile_cont(.5) WITHIN GROUP (ORDER BY score) AS median
                    FROM generate_series(1,7) weekday LEFT JOIN calendar ON extract(isodow FROM calendar.day)=weekday
                    LEFT JOIN daily USING(day) GROUP BY weekday ORDER BY weekday
                    """,
                    new
                    {
                        from,
                        end,
                        days,
                        band,
                        zone = zone.Id,
                    }
                );
            }
        );
    }
}
