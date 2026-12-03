using Dapper;
using Npgsql;

namespace Life;

static class Analysis
{
    internal static DynamicParameters Parameters(object range, Guid? preferredSource = null)
    {
        var parameters = new DynamicParameters(range);
        parameters.Add("caffeinated", JournalLabels.Get("Caffeinated"));
        parameters.Add("unknownKind", JournalLabels.Get("Unknown"));
        parameters.Add("preferredSource", preferredSource, System.Data.DbType.Guid);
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
            SELECT day,source_id,n.day IS NOT NULL AS has_night,n.start_at,n.end_at,n.seconds,n.score,r.hrv,r.rest
            FROM (SELECT * FROM nights WHERE day BETWEEN @from AND @to) n
            FULL JOIN readings r USING(day,source_id)
        ), candidates AS (
            SELECT day,array_agg(source_id ORDER BY source_id) ids,
                array_agg(source_id) FILTER(WHERE has_night) night_ids FROM facts GROUP BY day
        )
        SELECT d.day::date AS day,choice.id AS "sourceId",c.ids AS "candidateIds",
           n.start_at AS "startAt",n.end_at AS "endAt",n.seconds,n.score,n.hrv,n.rest AS "restingHeart",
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
        LEFT JOIN candidates c ON c.day=d.day::date
        CROSS JOIN LATERAL (SELECT CASE WHEN @preferredSource IS NOT NULL
            THEN CASE WHEN @preferredSource=ANY(c.ids) THEN @preferredSource END
            WHEN cardinality(c.night_ids)=1 THEN c.night_ids[1]
            WHEN cardinality(c.ids)=1 THEN c.ids[1] END AS id) choice
        LEFT JOIN facts n ON n.day=d.day::date AND n.source_id=choice.id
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
        static Task<IResult> Catalog(NpgsqlDataSource db, bool byDataset)
        {
            var group = byDataset ? ",p.dataset" : "";
            return Database.List(db, $"""
                SELECT p.source_id AS source,s.label,p.metric,p.unit{group},min(p.day) AS first,max(p.day) AS last
                FROM points p JOIN sources s ON s.id=p.source_id
                WHERE NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=p.source_id AND x.day=p.day)
                GROUP BY p.source_id,s.label,p.metric,p.unit{group}
                ORDER BY s.label,p.metric,p.unit{group},p.source_id
                """);
        }
        api.MapGet("/metrics", (bool? byDataset, NpgsqlDataSource db) => Catalog(db, byDataset == true));
        api.MapGet("/series", (NpgsqlDataSource db) => Catalog(db, true)).Produces<SeriesDescriptor[]>();
        api.MapGet("/series/{source:guid}/summary", SeriesSummary.Read)
            .Produces<SeriesPeriodSummary>().Produces(400)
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
        api.MapGet("/series/{source:guid}/daily", (Guid source, string metric, string dataset,
            DateOnly from, DateOnly to, HttpRequest request, NpgsqlDataSource db) =>
        {
            PeriodReports.ValidateRange(from, to);
            if (!request.Query.TryGetValue("unit", out var unit) || unit.Count != 1)
                throw new ArgumentException("Select the measurement unit for this series.");
            return Database.List(db, """
                WITH daily AS (
                    SELECT day,count(*) AS records,count(value) AS numeric,
                        min(value) AS minimum,percentile_cont(0.5) WITHIN GROUP (ORDER BY value) AS median,
                        max(value) AS maximum FROM points
                    WHERE source_id=@source AND dataset=@dataset AND metric=@metric AND unit=@unit
                        AND day BETWEEN @from AND @to
                        AND NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=@source AND x.day=points.day)
                    GROUP BY day
                )
                SELECT dates.day,coalesce(d.records,0) AS records,coalesce(d.numeric,0) AS numeric,
                    d.minimum,d.median,d.maximum
                FROM (SELECT @from::date+i AS day FROM generate_series(0,@to::date-@from::date) i) dates
                LEFT JOIN daily d USING(day) ORDER BY dates.day
                """, new { source, metric, dataset, unit = unit.ToString(), from, to });
        }).Produces<SeriesDaySummary[]>().Produces(400)
            .AddOpenApiOperationTransformer((operation, _, _) =>
            {
                operation.Parameters!.Add(ApiContract.Unit(true));
                return Task.CompletedTask;
            });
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
                        method = "sleep-caffeine-v2",
                        zone = zone.Id,
                    }
                );
            }
        );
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
                    FROM (SELECT day,max(seconds) seconds FROM nights WHERE day BETWEEN e.baseline_start AND e.end_day
                        GROUP BY day HAVING count(*)=1) unique_nights
                ) summary ORDER BY baseline_start DESC
                """
            )
        );
        Experiments.Map(api);
    }

    record Group(string Exposure, int Count, double Median);
}
