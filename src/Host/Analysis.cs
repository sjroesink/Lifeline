using Dapper;
using Npgsql;

namespace Life;

record ExperimentInput(string Name, DateOnly BaselineStart, DateOnly ChangeStart, DateOnly EndDay);

static class Analysis
{
    internal static DynamicParameters Parameters(object range)
    {
        var parameters = new DynamicParameters(range);
        parameters.Add("caffeinated", JournalLabels.Get("Caffeinated"));
        parameters.Add("unknownKind", JournalLabels.Get("Unknown"));
        return parameters;
    }

    internal const string Daily = """
        SELECT d.day::date AS day,n.start_at AS "startAt",n.end_at AS "endAt",n.seconds,n.score,
           (SELECT max(value) FROM points p WHERE p.metric='hrv.night' AND p.day=d.day::date) hrv,
           (SELECT max(value) FROM points p WHERE p.metric='heart.rest' AND p.day=d.day::date) AS "restingHeart",
           CASE WHEN n.start_at IS NULL THEN 'unknown'
             WHEN EXISTS(SELECT FROM entries e WHERE NOT deleted AND type IN ('coffee','tea','caffeine') AND observed_at>cutoff AND observed_at<n.start_at
                  AND (type='caffeine' OR values_json->>'kind'=@caffeinated)) THEN 'late'
             WHEN EXISTS(SELECT FROM entries e WHERE NOT deleted AND type IN ('coffee','tea') AND observed_at>cutoff AND observed_at<n.start_at
                  AND values_json->>'kind'=@unknownKind) THEN 'unknown'
             WHEN NOT EXISTS(SELECT FROM generate_series((cutoff AT TIME ZONE @zone)::date::timestamp,
                  ((n.start_at-interval '1 microsecond') AT TIME ZONE @zone)::date::timestamp,interval '1 day') checkday
                  WHERE NOT EXISTS(SELECT FROM entries e WHERE NOT deleted AND type='complete'
                     AND values_json->>'day'=to_char(checkday,'YYYY-MM-DD'))) THEN 'without'
             ELSE 'unknown' END exposure
        FROM generate_series(CAST(@from AS date)::timestamp,CAST(@to AS date)::timestamp,interval '1 day') d(day)
        LEFT JOIN nights n ON n.day=d.day::date
        CROSS JOIN LATERAL (SELECT n.start_at AT TIME ZONE @zone AS local_start) l
        CROSS JOIN LATERAL (SELECT ((l.local_start::date - CASE WHEN l.local_start::time <= time '14:00' THEN 1 ELSE 0 END)
             + time '14:00') AT TIME ZONE @zone AS cutoff) bounds
        """;

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/trends", (DateOnly end, int days, NpgsqlDataSource db, TimeZoneInfo zone) =>
        {
            if (days is < 1 or > 366)
                throw new ArgumentException("Select between 1 and 366 days.");
            return Database.List(
                db,
                "SELECT * FROM (SELECT daily.*,round(avg(seconds) OVER (ORDER BY day ROWS BETWEEN 6 PRECEDING AND CURRENT ROW)) AS \"movingSeconds\" FROM ("
                    + Daily
                    + ") daily) r WHERE day>=@displayStart ORDER BY day",
                Analysis.Parameters(
                    new
                    {
                        from = end.AddDays(1 - days - 6),
                        to = end,
                        displayStart = end.AddDays(1 - days),
                        zone = zone.Id,
                    }
                )
            );
        });
        api.MapGet("/days/{day}", async (DateOnly day, NpgsqlDataSource db, TimeZoneInfo zone) =>
        {
            await using var c = await db.OpenConnectionAsync();
            var args = Analysis.Parameters(
                new
                {
                    from = day,
                    to = day,
                    day,
                    zone = zone.Id,
                }
            );
            var json = await c.QuerySingleAsync<string>(
                """
                SELECT jsonb_build_object('night',to_jsonb(daily),
                  'environment',coalesce((SELECT jsonb_agg(to_jsonb(env)) FROM (
                    SELECT s.id,s.label,p.unit,round(CAST(sum(p.value*duration)/nullif(sum(duration),0) AS numeric),2) mean,
                        round(CAST(sum(duration)/nullif(extract(epoch FROM daily."endAt"-daily."startAt"),0) AS numeric),3) coverage
                    FROM sources s JOIN source_windows w ON w.source_id=s.id AND w.dataset='history'
                    CROSS JOIN LATERAL (
                      SELECT greatest(w.day::timestamp AT TIME ZONE @zone,daily."startAt") lo,
                        least((w.day+1)::timestamp AT TIME ZONE @zone,w.received_at,daily."endAt") hi
                    ) bounds CROSS JOIN LATERAL (
                      SELECT value,unit,extract(epoch FROM least(next_at,hi)-greatest(observed_at,lo)) duration
                      FROM (SELECT value,unit,observed_at,lead(observed_at,1,hi) OVER(ORDER BY observed_at) next_at
                        FROM points WHERE source_id=s.id AND dataset=w.dataset AND day=w.day AND metric='environment'
                          AND observed_at<hi) series
                    ) p WHERE s.kind='ha' AND daily."startAt" IS NOT NULL AND daily."endAt" IS NOT NULL
                    AND w.day BETWEEN (daily."startAt" AT TIME ZONE @zone)::date AND (daily."endAt" AT TIME ZONE @zone)::date
                    AND p.value IS NOT NULL AND duration>0
                    GROUP BY s.id,s.label,p.unit
                  ) env),'[]'::jsonb),
                  'beforeSleep',coalesce((SELECT jsonb_agg(to_jsonb(e) ORDER BY e."observedAt") FROM (
                    SELECT id,type,observed_at AS "observedAt",values_json AS values FROM entries
                    WHERE NOT deleted AND type IN ('coffee','alcohol','headache') AND observed_at>=daily."startAt"-interval '12 hours'
                      AND observed_at<daily."startAt") e),'[]'::jsonb),
                  'stages',coalesce((SELECT jsonb_object_agg(metric,value) FROM points WHERE dataset='sleep' AND day=@day),'{}'::jsonb),
                  'coverage',coalesce((SELECT jsonb_agg(jsonb_build_object('dataset',dataset,'count',record_count)) FROM source_windows WHERE day=@day),'[]'::jsonb)
                )::text FROM (
                """
                    + Daily
                    + ") daily",
                args
            );
            return Results.Text(json, "application/json");
        });
        api.MapGet("/metrics", (NpgsqlDataSource db) =>
            Database.List(
                db,
                "SELECT p.source_id AS source,s.label,p.metric,p.unit,min(p.day) AS first,max(p.day) AS last FROM points p JOIN sources s ON s.id=p.source_id GROUP BY p.source_id,s.label,p.metric,p.unit ORDER BY s.label,p.metric,p.unit"
            )
        );
        api.MapGet(
            "/series/{source:guid}/points",
            (Guid source, string metric, DateOnly day, NpgsqlDataSource db) =>
                Database.List(
                    db,
                    "SELECT observed_at AS at,value,state,unit FROM points WHERE source_id=@source AND metric=@metric AND day=@day ORDER BY observed_at LIMIT 10000",
                    new
                    {
                        source,
                        metric,
                        day,
                    }
                )
        );
        api.MapGet(
            "/analyses/compare",
            async (DateOnly end, int days, NpgsqlDataSource db, TimeZoneInfo zone) =>
            {
                if (days is < 1 or > 366)
                    throw new ArgumentException("Select between 1 and 366 days.");
                await using var c = await db.OpenConnectionAsync();
                var rows = (
                    await c.QueryAsync<Group>(
                        "SELECT exposure,count(*)::int AS Count,percentile_cont(0.5) WITHIN GROUP (ORDER BY seconds) median FROM ("
                            + Daily
                            + ") q WHERE seconds IS NOT NULL GROUP BY exposure",
                        Analysis.Parameters(
                            new
                            {
                                from = end.AddDays(1 - days),
                                to = end,
                                zone = zone.Id,
                            }
                        )
                    )
                ).ToList();
                var late = rows.Find(x => x.Exposure == "late");
                var without = rows.Find(x => x.Exposure == "without");
                double? difference =
                    late?.Count >= 5 && without?.Count >= 5
                        ? (late.Median - without.Median) / 60
                        : null;
                return Results.Ok(
                    new
                    {
                        groups = rows,
                        differenceMinutes = difference,
                        method = "sleep-caffeine-v1",
                        zone = zone.Id,
                    }
                );
            }
        );
        api.MapGet("/experiments", (NpgsqlDataSource db) =>
            Database.List(
                db,
                """
                SELECT e.*, (SELECT count(seconds) FROM nights WHERE day>=e.baseline_start AND day<e.change_start) baseline_n,
                 (SELECT avg(seconds)/60 FROM nights WHERE day>=e.baseline_start AND day<e.change_start) baseline_minutes,
                 (SELECT count(seconds) FROM nights WHERE day>=e.change_start AND day<=e.end_day) change_n,
                 (SELECT avg(seconds)/60 FROM nights WHERE day>=e.change_start AND day<=e.end_day) change_minutes
                FROM analysis_experiments e ORDER BY baseline_start DESC
                """
            )
        );
        api.MapPost("/experiments", async (ExperimentInput input, NpgsqlDataSource db) =>
        {
            if (
                string.IsNullOrWhiteSpace(input.Name)
                || input.Name.Length > 160
                || input.BaselineStart >= input.ChangeStart
                || input.ChangeStart > input.EndDay
            )
                throw new ArgumentException("Check the experiment name and phase boundaries.");
            await using var c = await db.OpenConnectionAsync();
            await c.ExecuteAsync(
                "INSERT INTO analysis_experiments VALUES(@id,@name,@baselineStart,@changeStart,@endDay)",
                new
                {
                    id = Guid.NewGuid(),
                    input.Name,
                    input.BaselineStart,
                    input.ChangeStart,
                    input.EndDay,
                }
            );
            return Results.NoContent();
        });
    }

    record Group(string Exposure, int Count, double Median);
}
