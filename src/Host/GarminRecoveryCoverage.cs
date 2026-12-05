using Dapper;
using Npgsql;
using System.Text.Json.Serialization;

namespace Life;

static class GarminRecoveryCoverage
{
    [JsonNumberHandling(JsonNumberHandling.Strict)]
    internal sealed record MetricHistory(string Metric, DateOnly? FirstDay, DateOnly? LastDay, int MeasuredDays);

    internal const string Observations = """
        WITH metrics(metric,dataset) AS (VALUES ('sleep','sleep'),('score','sleep'),('hrv','hrv'),('rest','heart')),
        observations AS (
            SELECT day,m.metric,1::bigint AS samples,m.value FROM nights n
            CROSS JOIN LATERAL (VALUES ('sleep',n.seconds::float8),('score',n.score)) m(metric,value)
            WHERE source_id=@id AND day BETWEEN @from AND @to AND m.value>'-Infinity'::float8 AND m.value<'Infinity'::float8
            UNION ALL
            SELECT day,CASE metric WHEN 'hrv.night' THEN 'hrv' ELSE 'rest' END,count(*),max(value)
            FROM points WHERE source_id=@id AND day BETWEEN @from AND @to AND value>'-Infinity'::float8 AND value<'Infinity'::float8
                AND ((dataset='hrv' AND metric='hrv.night' AND unit='ms') OR
                     (dataset='heart' AND metric='heart.rest' AND unit='bpm'))
            GROUP BY day,metric
        )
        """;

    internal static async Task<IResult> History(Guid id, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        var rows = (await connection.QueryAsync<MetricHistory>(new CommandDefinition(Observations + """
            , usable AS (
                SELECT metric,day FROM observations o WHERE samples=1
                    AND NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=@id AND x.day=o.day)
            )
            SELECT m.metric,min(u.day) AS FirstDay,max(u.day) AS LastDay,count(u.day)::int AS MeasuredDays
            FROM metrics m LEFT JOIN usable u USING(metric)
            WHERE EXISTS(SELECT FROM sources WHERE id=@id AND kind='garmin')
            GROUP BY m.metric ORDER BY m.metric
            """, new { id, from = DateOnly.MinValue, to = DateOnly.MaxValue }, cancellationToken: ct))).AsList();
        return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows);
    }

    sealed record Reading(
        DateOnly Day,
        string Metric,
        double? Value,
        string Status,
        DateTime? CheckedAt,
        bool RetryFailed
    );

    internal static async Task<IResult> Read(
        Guid id,
        DateOnly from,
        DateOnly to,
        NpgsqlDataSource db,
        TimeZoneInfo zone
    )
    {
        PeriodReports.ValidateRange(from, to);
        await using var connection = await db.OpenConnectionAsync();
        var readings = (
            await connection.QueryAsync<Reading>(
                Observations + """
                , calendar AS (
                    SELECT @from::date+i AS day FROM generate_series(0,@to::date-@from::date) i
                    WHERE EXISTS(SELECT FROM sources WHERE id=@id AND kind='garmin')
                )
                SELECT d.day,m.metric,CASE WHEN x.day IS NULL AND o.samples=1 THEN o.value END AS value,
                    CASE WHEN x.day IS NOT NULL THEN 'excluded'
                        WHEN o.samples>1 THEN 'ambiguous'
                        WHEN o.samples=1 AND coalesce(w.record_count,0)=0 THEN 'retained'
                        WHEN o.samples=1 THEN 'available'
                        WHEN w.day IS NULL THEN 'unimported'
                        ELSE 'missing' END AS status,
                    CASE WHEN x.day IS NULL THEN w.received_at END AS CheckedAt,
                    (x.day IS NULL AND j.last_error IS NOT NULL) AS RetryFailed
                FROM calendar d CROSS JOIN metrics m
                LEFT JOIN observations o ON o.day=d.day AND o.metric=m.metric
                LEFT JOIN source_windows w ON w.source_id=@id AND w.day=d.day AND w.dataset=m.dataset
                LEFT JOIN sync_jobs j ON j.source_id=@id AND j.day=d.day
                LEFT JOIN excluded_days x ON x.source_id=@id AND x.day=d.day
                ORDER BY d.day DESC,m.metric
                """,
                new
                {
                    id,
                    from,
                    to,
                }
            )
        ).ToArray();
        if (readings.Length == 0)
            return Results.NotFound();
        return Results.Ok(
            new
            {
                source = id,
                method = "garmin-recovery-check-v1",
                zone = zone.Id,
                from,
                to,
                availableDays = readings
                    .GroupBy(r => r.Metric)
                    .ToDictionary(g => g.Key, g => g.Count(r => r.Value.HasValue)),
                days = readings
                    .GroupBy(r => r.Day)
                    .Select(g => new
                    {
                        day = g.Key,
                        retryFailed = g.First().RetryFailed,
                        metrics = g.ToDictionary(
                            r => r.Metric,
                            r => new
                            {
                                r.Value,
                                r.Status,
                                r.CheckedAt,
                            }
                        ),
                    }),
            }
        );
    }
}
