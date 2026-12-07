using Dapper;
using Npgsql;

namespace Life;

static class SeriesPatterns
{
    internal const string Method = "series-calendar-median-v1";
    internal const int MinimumDays = 5;
    internal const string TimedSeries = """
        ((kind='ha' AND @dataset IN ('history','hourly'))
         OR (kind='weather' AND @dataset='weather-era5')
         OR (kind='air' AND @dataset='air-hourly'))
        """;

    internal static async Task<IResult> Read(Guid source, string dataset, string metric, DateOnly from, DateOnly to,
        HttpRequest request, NpgsqlDataSource db, TimeZoneInfo zone, CancellationToken ct)
    {
        PeriodReports.ValidateRange(from, to);
        if (!request.Query.TryGetValue("unit", out var unit) || unit.Count != 1)
            throw new ArgumentException("Select the measurement unit for this series.");

        await using var connection = await db.OpenConnectionAsync(ct);
        var cells = await connection.QueryAsync<SeriesPatternCell>(new CommandDefinition($"""
            WITH selection AS (
                SELECT id, {TimedSeries} AS timed
                FROM sources WHERE id=@source
            ), calendar AS (
                SELECT @from::date+offset_days AS day, x.day IS NOT NULL AS excluded
                FROM selection CROSS JOIN generate_series(0,@to::date-@from::date) offset_days
                LEFT JOIN excluded_days x ON x.source_id=selection.id AND x.day=@from::date+offset_days
            ), readings AS (
                SELECT p.day, p.value,
                    CASE WHEN selection.timed AND local.clock::date=p.day
                        THEN extract(hour FROM local.clock)::int / 6 END AS band
                FROM selection JOIN points p ON p.source_id=selection.id
                JOIN calendar c ON c.day=p.day AND NOT c.excluded
                CROSS JOIN LATERAL (SELECT p.observed_at AT TIME ZONE @zone AS clock) local
                WHERE p.day BETWEEN @from AND @to AND p.dataset=@dataset AND p.metric=@metric AND p.unit=@unit
                    AND p.value > '-Infinity'::float8 AND p.value < 'Infinity'::float8
            ), daily AS (
                SELECT day, CASE WHEN grouping(band)=1 THEN -1 ELSE band END AS band,
                    percentile_cont(0.5) WITHIN GROUP (ORDER BY value) AS median
                FROM readings GROUP BY GROUPING SETS ((day),(day,band))
            ), buckets AS (
                SELECT weekday, bands.slot AS band, count(c.day) AS possible, count(d.median) AS reported,
                    count(c.day) FILTER (WHERE c.excluded) AS excluded,
                    CASE WHEN count(d.median)>=@minimumDays
                        THEN percentile_cont(ARRAY[0.25,0.5,0.75]) WITHIN GROUP (ORDER BY d.median) END AS quartiles
                FROM selection CROSS JOIN generate_series(1,7) weekday
                CROSS JOIN LATERAL generate_series(-1,CASE WHEN selection.timed THEN 3 ELSE -1 END) bands(slot)
                LEFT JOIN calendar c ON extract(isodow FROM c.day)=weekday
                LEFT JOIN daily d ON d.day=c.day AND d.band=bands.slot
                GROUP BY weekday, bands.slot
            )
            SELECT weekday, band, possible, reported, excluded,
                quartiles[1] AS lower, quartiles[2] AS median, quartiles[3] AS upper
            FROM buckets ORDER BY band, weekday
            """, new { source, dataset, metric, unit = unit.ToString(), from, to, zone = zone.Id, minimumDays = MinimumDays },
            cancellationToken: ct));
        var result = cells.ToArray();
        return result.Length == 0 ? Results.NotFound() : Results.Ok(new SeriesPatternReport(
            Method, zone.Id, MinimumDays, result));
    }
}
