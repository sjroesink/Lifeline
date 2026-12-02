using Dapper;
using Npgsql;

namespace Life;

static class HomeCoverage
{
    internal static async Task<IResult> Read(
        Guid id,
        DateOnly day,
        NpgsqlDataSource db,
        TimeZoneInfo zone
    )
    {
        if (day.Year < 1990 || day == DateOnly.MaxValue)
            throw new ArgumentException("Select a supported import date.");
        await using var connection = await db.OpenConnectionAsync();
        var report = await connection.QuerySingleOrDefaultAsync<string>(
            """
            WITH selected AS (
                SELECT s.id, EXISTS(SELECT FROM excluded_days x WHERE x.source_id=s.id AND x.day=@day) AS excluded
                FROM sources s WHERE s.id=@id AND s.kind='ha'
            ), samples AS (
                SELECT CASE WHEN p.dataset='hourly' THEN p.metric
                        WHEN p.value IS NOT NULL THEN 'numeric'
                        WHEN lower(btrim(coalesce(p.state,''))) IN ('unknown','unavailable','') THEN 'unavailable'
                        ELSE 'state' END AS kind,
                    p.unit,p.observed_at,p.value,p.state
                FROM selected s JOIN points p ON p.source_id=s.id
                WHERE NOT s.excluded AND p.day=@day AND p.observed_at>=@start AND p.observed_at<@endAt
                    AND ((p.dataset='history' AND p.metric='environment') OR
                        (p.dataset='hourly' AND p.metric IN ('environment.hour.mean','environment.hour.min',
                            'environment.hour.max','environment.hour.sum') AND p.value IS NOT NULL))
            ), latest AS (
                SELECT DISTINCT ON (kind,unit) kind,unit,observed_at,value,
                    CASE WHEN value IS NULL THEN state END AS state,
                    count(*) OVER (PARTITION BY kind,unit) AS samples
                FROM samples ORDER BY kind,unit,observed_at DESC
            ), receipts AS (
                SELECT w.dataset,w.record_count AS records,w.received_at AS checked_at
                FROM selected s JOIN source_windows w ON w.source_id=s.id
                WHERE NOT s.excluded AND w.day=@day AND w.dataset IN ('history','hourly','hourly-unsupported')
            )
            SELECT jsonb_build_object('day',@day::date,'zone',@zone::text,'excluded',s.excluded,
                'retryFailed',NOT s.excluded AND EXISTS(SELECT FROM sync_jobs j WHERE j.source_id=s.id AND j.day=@day AND j.last_error IS NOT NULL),
                'readings',coalesce((SELECT jsonb_agg(to_jsonb(latest) ORDER BY kind,unit) FROM latest),'[]'::jsonb),
                'history',(SELECT to_jsonb(r) FROM receipts r WHERE dataset='history'),
                'recorder',(SELECT to_jsonb(r) FROM receipts r WHERE dataset<>'history'
                    ORDER BY checked_at DESC,dataset LIMIT 1))::text
            FROM selected s
            """,
            new
            {
                id,
                day,
                start = Database.Midnight(day, zone),
                endAt = Database.Midnight(day.AddDays(1), zone),
                zone = zone.Id,
            }
        );
        return report == null ? Results.NotFound() : Results.Text(report, "application/json");
    }
}
