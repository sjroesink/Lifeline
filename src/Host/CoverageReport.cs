using Dapper;
using Npgsql;

namespace Life;

static class CoverageReport
{
    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/connections/{id:guid}/coverage/garmin-recovery", GarminRecoveryCoverage.Read);
        api.MapGet("/connections/{id:guid}/coverage/garmin-recovery/history", GarminRecoveryCoverage.History)
            .Produces<GarminRecoveryCoverage.MetricHistory[]>().Produces(404);
        api.MapPost("/connections/{id:guid}/coverage/garmin-recovery/compare", GarminRecoveryComparison.Run)
            .Produces<GarminRecoveryComparisonReport>().Produces(400).Produces(404).Produces(409);
        api.MapGet("/connections/{id:guid}/coverage/home-assistant", HomeCoverage.Read);
        api.MapPost("/connections/{id:guid}/coverage/home-assistant/compare", HomeComparison.Run)
            .Produces<HomeComparisonReport>().Produces(400).Produces(404).Produces(409);
        api.MapGet(
            "/connections/{id:guid}/coverage/summary",
            async (Guid id, DateOnly from, DateOnly to, NpgsqlDataSource db, TimeZoneInfo zone) =>
            {
                PeriodReports.ValidateRange(from, to);
                await using var connection = await db.OpenConnectionAsync();
                var report = await connection.QuerySingleOrDefaultAsync<string>(
                    """
                    WITH calendar AS (
                        SELECT @from::date + i AS day FROM generate_series(0,@to::date-@from::date) i
                    ), windows AS (
                        SELECT w.day,w.dataset,w.record_count FROM source_windows w
                        WHERE w.source_id=@id AND w.day BETWEEN @from AND @to
                            AND NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=@id AND x.day=w.day)
                    ), daily AS (
                        SELECT c.day, CASE WHEN x.day IS NOT NULL THEN 'excluded'
                            WHEN bool_or(w.record_count>0) THEN 'populated'
                            WHEN bool_or(w.dataset='hourly-unsupported') THEN 'unsupported'
                            WHEN count(w.dataset)>0 THEN 'empty' ELSE 'unimported' END state
                        FROM calendar c LEFT JOIN windows w USING(day)
                        LEFT JOIN excluded_days x ON x.source_id=@id AND x.day=c.day GROUP BY c.day,x.day
                    ), datasets AS (
                        SELECT dataset,count(*) FILTER(WHERE record_count>0) AS populated,
                            count(*) FILTER(WHERE record_count=0 AND dataset<>'hourly-unsupported') AS empty,
                            count(*) FILTER(WHERE dataset='hourly-unsupported') AS unsupported,
                            sum(record_count) AS records FROM windows GROUP BY dataset
                    )
                    SELECT jsonb_build_object('method','import-window-coverage-v1','source',s.id,'zone',@zone::text,
                        'from',@from::date,'to',@to::date,'days',@to::date-@from::date+1,
                        'counts',(SELECT jsonb_build_object(
                            'populated',count(*) FILTER(WHERE state='populated'),'empty',count(*) FILTER(WHERE state='empty'),
                            'unsupported',count(*) FILTER(WHERE state='unsupported'),'unimported',count(*) FILTER(WHERE state='unimported'),
                            'excluded',count(*) FILTER(WHERE state='excluded')) FROM daily),
                        'datasets',coalesce((SELECT jsonb_agg(to_jsonb(datasets) ORDER BY dataset) FROM datasets),'[]'::jsonb))::text
                    FROM sources s WHERE s.id=@id
                    """,
                    new
                    {
                        id,
                        from,
                        to,
                        zone = zone.Id,
                    }
                );
                return report == null
                    ? Results.NotFound()
                    : Results.Text(report, "application/json");
            }
        );
    }
}
