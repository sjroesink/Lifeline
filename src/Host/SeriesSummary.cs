using Dapper;
using Npgsql;
using System.Globalization;

namespace Life;

static class SeriesSummary
{
    internal static async Task<IResult> Read(Guid source, string dataset, string metric, DateOnly from, DateOnly to,
        string? fromClock, string? untilClock, bool? strictStart, HttpRequest request, NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct)
    {
        PeriodReports.ValidateRange(from, to);
        if (!request.Query.TryGetValue("unit", out var unit) || unit.Count != 1)
            throw new ArgumentException("Select the measurement unit for this series.");
        static bool ValidClock(string? clock) => clock == null ||
            TimeOnly.TryParseExact(clock, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
        if (!ValidClock(fromClock) || !ValidClock(untilClock) || (fromClock != null && fromClock == untilClock)
            || (strictStart == true && fromClock == null))
            throw new ArgumentException("Select distinct local clock limits in HH:mm format.");
        await using var connection = await db.OpenConnectionAsync(ct);
        var result = await connection.QuerySingleAsync<SeriesPeriodSummary>(new CommandDefinition("""
            WITH selected AS MATERIALIZED (
                SELECT p.day,p.observed_at,
                    CASE WHEN p.value > '-Infinity'::float8 AND p.value < 'Infinity'::float8 THEN p.value END AS value,
                    p.state
                FROM points p
                CROSS JOIN LATERAL (SELECT (p.observed_at AT TIME ZONE @zone)::time AS clock) local
                CROSS JOIN LATERAL (SELECT
                    @fromClock::time IS NULL OR CASE WHEN @strict THEN local.clock > @fromClock::time
                        ELSE local.clock >= @fromClock::time END AS above_start,
                    @untilClock::time IS NULL OR local.clock < @untilClock::time AS below_end) bounds
                WHERE p.source_id=@source AND p.dataset=@dataset AND p.metric=@metric AND p.unit=@unit
                  AND p.day BETWEEN @from AND @to
                  AND NOT EXISTS(SELECT FROM excluded_days x WHERE x.source_id=p.source_id AND x.day=p.day)
                  AND CASE WHEN @fromClock::time > @untilClock::time THEN above_start OR below_end
                      ELSE above_start AND below_end END
            ), totals AS (
                SELECT count(*) AS records,count(value) AS numeric,count(DISTINCT day) AS daysWithRecords,
                    count(DISTINCT day) FILTER (WHERE value IS NOT NULL) AS daysWithNumbers,
                    min(value) AS minimum,max(value) AS maximum,avg(value) AS mean,
                    percentile_cont(0.5) WITHIN GROUP (ORDER BY value) AS median FROM selected
            )
            SELECT records,numeric,daysWithRecords,daysWithNumbers,minimum,maximum,mean,median,
                (SELECT min(observed_at) FROM selected WHERE value=minimum) AS minimumAt,
                (SELECT min(observed_at) FROM selected WHERE value=maximum) AS maximumAt,
                last.observed_at AS latestAt,last.value AS latestValue,last.state AS latestState
            FROM totals LEFT JOIN LATERAL (
                SELECT observed_at,value,state FROM selected ORDER BY observed_at DESC,day DESC LIMIT 1
            ) last ON true
            """, new { source, dataset, metric, from, to, unit = unit.ToString(), fromClock, untilClock,
                strict = strictStart == true, zone = zone.Id }, cancellationToken: ct));
        return Results.Ok(result);
    }
}
