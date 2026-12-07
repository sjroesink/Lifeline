using Dapper;
using Npgsql;

namespace Life;

static class Analysis
{
    internal static DynamicParameters Parameters(object range, Guid? preferredSource = null, string cutoffClock = "14:00")
    {
        var parameters = new DynamicParameters(range);
        parameters.Add("caffeinated", JournalLabels.Get("Caffeinated"));
        parameters.Add("unknownKind", JournalLabels.Get("Unknown"));
        parameters.Add("preferredSource", preferredSource, System.Data.DbType.Guid);
        parameters.Add("cutoffClock", cutoffClock);
        return parameters;
    }

    internal const string Daily = """
        WITH readings AS (
            SELECT day,source_id,
                CASE WHEN count(*) FILTER(WHERE metric='hrv.night')=1
                    THEN max(value) FILTER(WHERE metric='hrv.night') END hrv,
                CASE WHEN count(*) FILTER(WHERE metric='heart.rest')=1
                    THEN max(value) FILTER(WHERE metric='heart.rest') END rest
            FROM points WHERE day BETWEEN @from AND @to AND value IS NOT NULL
                AND metric IN ('hrv.night','heart.rest')
                AND ((metric='hrv.night' AND unit='ms') OR (metric='heart.rest' AND unit='bpm'))
            GROUP BY day,source_id
        ), facts AS (
            SELECT day,source_id,n.day IS NOT NULL AS has_night,n.start_at,n.end_at,n.seconds,n.score,
                n.duration_corrected,n.score_corrected,r.hrv,r.rest
            FROM (SELECT * FROM effective_nights WHERE day BETWEEN @from AND @to) n
            FULL JOIN readings r USING(day,source_id)
        ), candidates AS (
            SELECT day,array_agg(source_id ORDER BY source_id) ids,
                array_agg(source_id) FILTER(WHERE has_night) night_ids FROM facts GROUP BY day
        )
        SELECT d.day::date AS day,choice.id AS "sourceId",c.ids AS "candidateIds",
           n.start_at AS "startAt",n.end_at AS "endAt",n.seconds,n.score,n.hrv,n.rest AS "restingHeart",
           n.has_night AS "hasNight",n.duration_corrected AS "durationCorrected",n.score_corrected AS "scoreCorrected",
           CASE reason WHEN 'late' THEN 'late' WHEN 'without' THEN 'without' ELSE 'unknown' END exposure,reason AS "exposureReason"
        FROM generate_series(CAST(@from AS date)::timestamp,CAST(@to AS date)::timestamp,interval '1 day') d(day)
        LEFT JOIN candidates c ON c.day=d.day::date
        CROSS JOIN LATERAL (SELECT CASE WHEN @preferredSource IS NOT NULL
            THEN CASE WHEN @preferredSource=ANY(c.ids) THEN @preferredSource END
            WHEN cardinality(c.night_ids)=1 THEN c.night_ids[1]
            WHEN cardinality(c.ids)=1 THEN c.ids[1] END AS id) choice
        LEFT JOIN facts n ON n.day=d.day::date AND n.source_id=choice.id
        CROSS JOIN LATERAL (SELECT n.start_at AT TIME ZONE @zone AS local_start) l
        -- Pick the latest cutoff before bedtime. During a repeated hour the first occurrence
        -- can precede bedtime even when its wall clock appears later. Keep that window unknown.
        CROSS JOIN LATERAL (
            SELECT CASE WHEN options=1 THEN first_at END AS cutoff
            FROM (VALUES (0),(1)) days_back(offset_days)
            CROSS JOIN LATERAL (SELECT (l.local_start::date-offset_days)+CAST(@cutoffClock AS time) AS wall) w
            CROSS JOIN LATERAL (
                SELECT count(DISTINCT candidate) AS options,min(candidate) AS first_at
                FROM (VALUES (w.wall - interval '1 day'),(w.wall + interval '1 day')) nearby(probe)
                CROSS JOIN LATERAL (SELECT (((probe AT TIME ZONE @zone) AT TIME ZONE 'UTC')+(w.wall-probe))
                    AT TIME ZONE 'UTC' AS candidate) instants
                WHERE candidate AT TIME ZONE @zone=w.wall
            ) resolved
            WHERE offset_days=1 OR w.wall<l.local_start OR first_at<n.start_at
            ORDER BY offset_days LIMIT 1
        ) bounds
        CROSS JOIN LATERAL (SELECT CASE
            WHEN choice.id IS NULL AND cardinality(c.ids)>1 THEN 'overlappingSources'
            WHEN n.start_at IS NULL THEN 'missingStart'
            WHEN cutoff IS NULL THEN 'uncertainCutoff'
            WHEN EXISTS(SELECT FROM entries e WHERE NOT deleted AND type IN ('coffee','tea','caffeine') AND observed_at>cutoff AND observed_at<n.start_at
                AND (type='caffeine' OR values_json->>'kind'=@caffeinated)) THEN 'late'
            WHEN EXISTS(SELECT FROM entries e WHERE NOT deleted AND type IN ('coffee','tea') AND observed_at>cutoff AND observed_at<n.start_at
                AND values_json->>'kind'=@unknownKind) THEN 'unknownDrink'
            WHEN EXISTS(SELECT FROM generate_series((cutoff AT TIME ZONE @zone)::date::timestamp,
                ((n.start_at-interval '1 microsecond') AT TIME ZONE @zone)::date::timestamp,interval '1 day') checkday
                WHERE NOT EXISTS(SELECT FROM entries e WHERE NOT deleted AND type='complete' AND e.zone=@zone
                    AND values_json->>'day'=to_char(checkday,'YYYY-MM-DD'))) THEN 'incompleteDiary'
            ELSE 'without' END AS reason) diary
        """;

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/days/{day}/environment", NightSensorHistory.Read)
            .Produces<NightSensorHistory.NightSensorPage>().Produces(400).Produces(404);
        api.MapGet("/trends", (DateOnly end, int days, NpgsqlDataSource db, TimeZoneInfo zone) =>
        {
            if (days is < 1 or > 366)
                throw new ArgumentException("Select between 1 and 366 days.");
            return Database.List(
                db,
                "SELECT * FROM (SELECT day,\"startAt\",\"endAt\",seconds,score,hrv,\"restingHeart\",exposure,round(avg(seconds) OVER (ORDER BY day ROWS BETWEEN 6 PRECEDING AND CURRENT ROW)) AS \"movingSeconds\" FROM ("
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
        api.MapGet(
            "/days/{day}",
            async (DateOnly day, Guid? source, NpgsqlDataSource db, TimeZoneInfo zone) =>
            {
                await using var c = await db.OpenConnectionAsync();
                var args = Analysis.Parameters(
                    new
                    {
                        from = day,
                        to = day,
                        day,
                        zone = zone.Id,
                    },
                    source
                );
                var json = await c.QuerySingleAsync<string>(
                    """
                    SELECT jsonb_build_object('night',to_jsonb(daily)-'candidateIds',
                      'hrvSource',(SELECT jsonb_build_object('id',s.id,'kind',s.kind,'label',s.label,
                          'nextRun',s.next_run,'paused',s.paused,'startDay',s.start_day)
                        FROM sources s WHERE daily.hrv IS NULL AND (s.id=daily."sourceId"
                          OR (daily."candidateIds" IS NULL AND s.kind='garmin'))),
                      'sources',coalesce((SELECT jsonb_agg(jsonb_build_object('id',id,'label',label) ORDER BY label,id)
                        FROM sources WHERE id=ANY(daily."candidateIds")),'[]'::jsonb),
                      'environment',coalesce((SELECT jsonb_agg(to_jsonb(env)) FROM (
                        SELECT id,label,unit,round((weighted_sum/covered_seconds)::numeric,2) mean,
                            round((covered_seconds/extract(epoch FROM daily."endAt"-daily."startAt"))::numeric,3) coverage
                        FROM night_environment(daily."startAt",daily."endAt",@zone)
                      ) env),'[]'::jsonb),
                      'beforeSleep',coalesce((SELECT jsonb_agg(to_jsonb(e) ORDER BY e."observedAt") FROM (
                        SELECT id,type,observed_at AS "observedAt",values_json AS values FROM entries
                        WHERE NOT deleted AND type IN ('coffee','alcohol','headache') AND observed_at>=daily."startAt"-interval '12 hours'
                          AND observed_at<daily."startAt") e),'[]'::jsonb),
                      'stages',coalesce((SELECT jsonb_object_agg(metric,value) FROM (
                          SELECT metric,max(value) value FROM points WHERE source_id=daily."sourceId"
                              AND dataset='sleep' AND day=@day AND unit='s' AND value IS NOT NULL
                          GROUP BY metric HAVING count(*)=1) stages),'{}'::jsonb),
                      'sleepRespiration',(SELECT max(value) FROM points WHERE source_id=daily."sourceId"
                          AND dataset='sleep' AND day=@day AND metric='sleep.respiration' AND unit='/min'
                          AND value>0 HAVING count(*)=1),
                      'coverage',coalesce((SELECT jsonb_agg(jsonb_build_object('source',s.id,'label',s.label,
                        'dataset',w.dataset,'count',w.record_count) ORDER BY s.label,s.id,w.dataset)
                        FROM source_windows w JOIN sources s ON s.id=w.source_id WHERE w.day=@day),'[]'::jsonb)
                    )::text FROM (
                    """
                        + Daily
                        + ") daily",
                    args
                );
                return Results.Text(json, "application/json");
            }
        );
        static Task<IResult> Catalog(NpgsqlDataSource db, bool byDataset, bool numericOnly = false)
        {
            var group = byDataset ? ",p.dataset" : "";
            return Database.List(db, $"""
                SELECT p.source_id AS source,s.label,p.metric,p.unit{group},min(p.day) AS first,max(p.day) AS last
                FROM points p JOIN sources s ON s.id=p.source_id
                WHERE NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=p.source_id AND x.day=p.day)
                    {(numericOnly ? "AND p.value > '-Infinity'::float8 AND p.value < 'Infinity'::float8" : "")}
                GROUP BY p.source_id,s.label,p.metric,p.unit{group}
                ORDER BY s.label,p.metric,p.unit{group},p.source_id
                """);
        }
        api.MapGet("/metrics", (bool? byDataset, NpgsqlDataSource db) => Catalog(db, byDataset == true));
        api.MapGet("/series", (bool? numericOnly, NpgsqlDataSource db) => Catalog(db, true, numericOnly == true)).Produces<SeriesDescriptor[]>();
        api.MapGet("/series/{source:guid}/patterns", SeriesPatterns.Read)
            .Produces<SeriesPatternReport>().Produces(400).Produces(404)
            .WithDescription("Aggregates finite observations to one median per source day and, when supported, per six-hour local-time band. Band -1 represents a full day. Weekdays use ISO numbering.")
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Parameters!.Add(ApiContract.Unit(true));
                return Task.CompletedTask;
            });
        api.MapGet("/series/{source:guid}/summary", SeriesSummary.Read)
            .Produces<SeriesPeriodSummary>().Produces(400)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Parameters!.Add(ApiContract.Unit(true));
                return Task.CompletedTask;
            });
        api.MapGet("/series/{source:guid}/calendar", SeriesCalendar.Read)
            .Produces<SeriesCalendarBucket[]>().Produces(400)
            .WithDescription("Calendar buckets over up to 3,660 source reporting days. ISO weeks start Monday. Values summarize daily medians of finite readings. Empty and excluded days are reported separately.")
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Parameters!.Add(ApiContract.Unit(true));
                return Task.CompletedTask;
            });
        api.MapGet("/series/{source:guid}/points", SeriesPoints.Read)
            .Produces<MeasurementPage>().Produces(400)
            .WithDescription("Supply pageSize (1–1000) or cursor to receive a page. Omitting both returns up to 10,000 readings in a legacy array.")
            .AddOpenApiOperationTransformer(async (operation, context, ct) =>
            {
                operation.Parameters!.Add(ApiContract.Unit(false));
                var media = operation.Responses!["200"].Content!["application/json"];
                var legacy = await context.GetOrCreateSchemaAsync(typeof(LegacyReading[]), cancellationToken: ct);
                media.Schema = new Microsoft.OpenApi.OpenApiSchema { OneOf = [media.Schema!, legacy] };
            });
        api.MapGet("/series/{source:guid}/export", SeriesExport.Download).WithBinaryDownload("text/csv").Produces(400)
            .WithDescription("Export one source, dataset, metric and unit over inclusive source reporting days. Excluded days are omitted. Rows include UTC and offset-aware local timestamps and distinguish numeric, state, missing and non-finite readings.")
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Parameters!.Add(ApiContract.Unit(true));
                return Task.CompletedTask;
            });
        api.MapGet("/series/{source:guid}/bins", (Guid source, string metric, string dataset,
            DateOnly day, int minutes, bool? calendarDay, HttpRequest request, NpgsqlDataSource db, TimeZoneInfo zone) =>
        {
            if (minutes is not (5 or 15) || !request.Query.TryGetValue("unit", out var unit) || unit.Count != 1)
                throw new ArgumentException("Choose a unit and a five- or fifteen-minute resolution.");
            var start = calendarDay == true ? Database.Midnight(day, zone) : DateTime.UnixEpoch;
            var dayFilter = calendarDay == true ? "observed_at>=@start AND observed_at<@end" : "day=@day";
            return Database.List(db, $"""
                WITH readings AS (
                    SELECT date_bin(make_interval(mins=>@minutes),observed_at,@start::timestamptz) AS start,
                        CASE WHEN value > '-Infinity'::float8 AND value < 'Infinity'::float8 THEN value END AS value
                    FROM points p WHERE source_id=@source AND {dayFilter} AND dataset=@dataset AND metric=@metric AND unit=@unit
                        AND NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=p.source_id AND x.day=p.day)
                )
                SELECT start,count(*) AS records,count(value) AS numeric,avg(value::numeric)::float8 AS mean,
                    min(value) AS minimum,max(value) AS maximum FROM readings GROUP BY start ORDER BY start
                """, new { source, metric, dataset, unit = unit.ToString(), day, minutes, start,
                    end = calendarDay == true ? Database.Midnight(day.AddDays(1), zone) : DateTime.UnixEpoch });
        }).Produces<SeriesTimeBin[]>().Produces(400)
            .WithDescription("Nonempty elapsed-time bins for one source reporting day. Set calendarDay to align observations to the platform day starting at local midnight. Counts include state changes. Means use finite numeric observations.")
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Parameters!.Add(ApiContract.Unit(true));
                return Task.CompletedTask;
            });
        api.MapGet("/series/{source:guid}/daily", (Guid source, string metric, string dataset,
            DateOnly from, DateOnly to, HttpRequest request, NpgsqlDataSource db) =>
        {
            PeriodReports.ValidateRange(from, to);
            if (!request.Query.TryGetValue("unit", out var unit) || unit.Count != 1)
                throw new ArgumentException("Select the measurement unit for this series.");
            var lookback = DateOnly.FromDayNumber(Math.Max(0, from.DayNumber - 6));
            return Database.List(db, DailySeries.History, new { source, metric, dataset, unit = unit.ToString(),
                from = lookback, displayStart = from, to });
        }).Produces<SeriesDaySummary[]>().Produces(400)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Parameters!.Add(ApiContract.Unit(true));
                return Task.CompletedTask;
            });
        api.MapGet("/analyses/compare", CaffeineSleep.Read).Produces<CaffeineReport>().Produces(400);
        api.MapGet("/analyses/compare/nights", CaffeineSleep.Nights).Produces<CaffeineNight[]>().Produces(400);
        api.MapGet("/experiments", (NpgsqlDataSource db) =>
            Database.List(
                db,
                """
                SELECT e.*, (SELECT max(version) FROM experiment_protocols p WHERE p.experiment_id=e.id) version, summary.*
                FROM analysis_experiments e CROSS JOIN LATERAL (
                    SELECT count(seconds) FILTER(WHERE day<e.change_start) baseline_n,
                        avg(seconds) FILTER(WHERE day<e.change_start)/60 baseline_minutes,
                        count(seconds) FILTER(WHERE day>=e.change_start) change_n,
                        avg(seconds) FILTER(WHERE day>=e.change_start)/60 change_minutes
                    FROM (SELECT day,max(seconds) seconds FROM effective_nights WHERE day BETWEEN e.baseline_start AND e.end_day
                        GROUP BY day HAVING count(*)=1) unique_nights
                ) summary ORDER BY baseline_start DESC
                """
            )
        );
        Experiments.Map(api);
    }

}
