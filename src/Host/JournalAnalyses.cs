using Dapper;
using Npgsql;

namespace Life;

static class JournalAnalyses
{
    record AlcoholNight(string Exposure, double? Hrv, double? Glasses);

    static DateOnly RangeStart(DateOnly end, int days)
    {
        if (days is < 1 or > 366 || end.Year < 1990)
            throw new ArgumentException("Select between one and 366 calendar days.");
        return end.AddDays(1 - days);
    }

    internal static void Map(RouteGroupBuilder api)
    {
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
                band ??= "all";
                if (band is not ("all" or "night" or "morning" or "afternoon" or "evening"))
                    throw new ArgumentException("Unknown time of day.");
                return Database.List(
                    db,
                    """
                    WITH measurements AS (
                        SELECT (observed_at AT TIME ZONE @zone)::date AS day, (values_json->>'score')::numeric score,
                            CASE WHEN extract(hour FROM observed_at AT TIME ZONE @zone)<6 THEN 'night'
                                 WHEN extract(hour FROM observed_at AT TIME ZONE @zone)<12 THEN 'morning'
                                 WHEN extract(hour FROM observed_at AT TIME ZONE @zone)<18 THEN 'afternoon'
                                 ELSE 'evening' END band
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
