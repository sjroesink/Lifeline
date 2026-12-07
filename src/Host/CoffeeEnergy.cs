using Dapper;
using Npgsql;

namespace Life;

internal sealed record CoffeeEnergyBand(int FromMinutes, int ToMinutes, int Days, int CheckIns, double? MedianScore);
internal sealed record CoffeeEnergyDay(DateOnly Day, int CheckIns, int Matched, int SameTime, int NoRecordedCoffee,
    double? MedianDelayMinutes);
internal sealed record CoffeeEnergyReport(DateOnly From, DateOnly End, string Zone, string Band, int CalendarDays,
    int MaxLagMinutes, int CheckIns, int Matched, int SameTime, int NoRecordedCoffee,
    double? MedianDailyDelayMinutes,
    IReadOnlyList<CoffeeEnergyBand> Groups, IReadOnlyList<CoffeeEnergyDay> Days);

internal static class CoffeeEnergy
{
    const int Short = 30;
    const int Medium = 120;
    const int Long = 240;
    const int Maximum = 480;
    static readonly int[] Limits = [0, Short, Medium, Long, Maximum];

    sealed record Rollup(DateOnly Day, int? Bucket, bool DayTotal, int CheckIns, int Matched, int SameTime,
        int NoRecordedCoffee, double? MedianDelayMinutes, double? MedianScore);

    internal static async Task<CoffeeEnergyReport> Read(DateOnly end, int days, string? band, NpgsqlDataSource db,
        TimeZoneInfo zone, CancellationToken ct)
    {
        var from = JournalAnalyses.RangeStart(end, days);
        band = JournalAnalyses.TimeOfDay(band);
        await using var connection = await db.OpenConnectionAsync(ct);
        var values = (await connection.QueryAsync<Rollup>(new CommandDefinition($"""
            WITH check_ins AS (
                SELECT observed_at, (observed_at AT TIME ZONE @zone)::date AS day,
                    {JournalAnalyses.TimeOfDaySql} AS local_band,
                    CASE WHEN jsonb_typeof(values_json->'score')='number' THEN (values_json->>'score')::numeric END AS score
                FROM entries
                WHERE NOT deleted AND type='energy' AND type_version IN (1,2)
                    AND observed_at>=(@from::date::timestamp AT TIME ZONE @zone)
                    AND observed_at<((@end::date+1)::timestamp AT TIME ZONE @zone)
            ), elapsed AS (
                SELECT e.day,e.score,extract(epoch FROM (e.observed_at-c.observed_at))/60 AS minutes
                FROM check_ins e
                LEFT JOIN LATERAL (
                    SELECT observed_at FROM entries
                    WHERE NOT deleted AND type='coffee'
                        AND observed_at BETWEEN e.observed_at-(@maximum*interval '1 minute') AND e.observed_at
                    ORDER BY observed_at DESC LIMIT 1
                ) c ON true
                WHERE e.score BETWEEN 1 AND 5 AND (@band='all' OR e.local_band=@band)
            ), categorized AS (
                SELECT *,CASE WHEN minutes IS NULL OR minutes=0 THEN NULL
                    WHEN minutes<{Short} THEN 0 WHEN minutes<{Medium} THEN 1 WHEN minutes<{Long} THEN 2 ELSE 3 END AS bucket
                FROM elapsed
            )
            SELECT day,bucket,grouping(bucket)=1 AS DayTotal,count(*)::int AS CheckIns,
                count(*) FILTER(WHERE bucket IS NOT NULL)::int AS Matched,
                count(*) FILTER(WHERE minutes=0)::int AS SameTime,
                count(*) FILTER(WHERE minutes IS NULL)::int AS NoRecordedCoffee,
                percentile_cont(.5) WITHIN GROUP (ORDER BY minutes) FILTER(WHERE bucket IS NOT NULL) AS MedianDelayMinutes,
                percentile_cont(.5) WITHIN GROUP (ORDER BY score) AS MedianScore
            FROM categorized GROUP BY GROUPING SETS ((day),(day,bucket))
            HAVING grouping(bucket)=1 OR bucket IS NOT NULL
            """, new { from, end, zone = zone.Id, band, maximum = Maximum }, cancellationToken: ct))).AsList();

        var daily = values.Where(row => row.DayTotal).OrderBy(row => row.Day)
            .Select(row => new CoffeeEnergyDay(row.Day, row.CheckIns, row.Matched, row.SameTime, row.NoRecordedCoffee, row.MedianDelayMinutes))
            .ToArray();
        var byBucket = values.Where(row => !row.DayTotal).ToLookup(row => row.Bucket);
        var groups = Enumerable.Range(0, Limits.Length - 1).Select(index =>
        {
            var group = byBucket[index];
            var scores = group.Select(row => row.MedianScore!.Value).ToArray();
            return new CoffeeEnergyBand(Limits[index], Limits[index + 1], scores.Length, group.Sum(row => row.CheckIns),
                scores.Length == 0 ? null : Statistics.Median(scores));
        }).ToArray();
        var delays = daily.Where(row => row.MedianDelayMinutes.HasValue)
            .Select(row => row.MedianDelayMinutes.GetValueOrDefault()).ToArray();
        return new(from, end, zone.Id, band, days, Maximum, daily.Sum(row => row.CheckIns), daily.Sum(row => row.Matched),
            daily.Sum(row => row.SameTime), daily.Sum(row => row.NoRecordedCoffee),
            delays.Length == 0 ? null : Statistics.Median(delays), groups, daily);
    }
}
