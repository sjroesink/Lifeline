using Dapper;
using Npgsql;

namespace Life;

static class GarminRecoveryCoverage
{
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
                """
                WITH summaries AS (
                    SELECT day,metric,count(*) AS samples,max(value) AS value FROM points
                    WHERE source_id=@id AND day BETWEEN @from AND @to AND value IS NOT NULL AND
                        ((dataset='hrv' AND metric='hrv.night' AND unit='ms') OR
                         (dataset='heart' AND metric='heart.rest' AND unit='bpm'))
                    GROUP BY day,metric
                ), calendar AS (
                    SELECT @from::date+i AS day FROM generate_series(0,@to::date-@from::date) i
                    WHERE EXISTS(SELECT FROM sources WHERE id=@id AND kind='garmin')
                )
                SELECT d.day,m.metric,CASE WHEN x.day IS NULL AND m.samples=1 THEN m.value END AS value,
                    CASE WHEN x.day IS NOT NULL THEN 'excluded'
                        WHEN m.samples>1 THEN 'ambiguous'
                        WHEN m.samples=1 AND coalesce(w.record_count,0)=0 THEN 'retained'
                        WHEN m.samples=1 THEN 'available'
                        WHEN w.day IS NULL THEN 'unimported'
                        ELSE 'missing' END AS status,
                    CASE WHEN x.day IS NULL THEN w.received_at END AS CheckedAt,
                    (x.day IS NULL AND j.last_error IS NOT NULL) AS RetryFailed
                FROM calendar d
                LEFT JOIN nights n ON n.source_id=@id AND n.day=d.day
                LEFT JOIN summaries h ON h.day=d.day AND h.metric='hrv.night'
                LEFT JOIN summaries r ON r.day=d.day AND r.metric='heart.rest'
                CROSS JOIN LATERAL (VALUES
                    ('sleep','sleep',CASE WHEN n.seconds IS NOT NULL THEN 1 ELSE 0 END,n.seconds::float8),
                    ('score','sleep',CASE WHEN n.score IS NOT NULL THEN 1 ELSE 0 END,n.score),
                    ('hrv','hrv',h.samples,h.value),('rest','heart',r.samples,r.value)
                ) m(metric,dataset,samples,value)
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
