using Dapper;
using Npgsql;

namespace Life;

static class AnomalyReports
{
    const int Lookback = 28,
        MinimumReference = 14;
    const double Threshold = 3.5;

    record Reading(Guid? Source, double? Value);

    internal static void Map(RouteGroupBuilder api)
    {
        api.MapGet(
            "/analyses/anomalies",
            async (string metric, DateOnly end, int days, NpgsqlDataSource db, TimeZoneInfo zone) =>
            {
                if (
                    !RecoveryDay.Units.ContainsKey(metric)
                    || days is < 1 or > 366
                    || end.Year < 1990
                )
                    throw new ArgumentException(
                        "Select a known metric and one to 366 calendar days."
                    );
                var from = end.AddDays(1 - days);
                await using var connection = await db.OpenConnectionAsync();
                var readings = (
                    await connection.QueryAsync<Reading>(
                        """
                        WITH readings AS (
                            SELECT day, source_id, CASE @metric WHEN 'sleep' THEN seconds/60.0 ELSE score END AS v
                            FROM nights WHERE @metric IN ('sleep','score') AND day BETWEEN @start AND @end
                            UNION ALL
                            SELECT day,source_id,value FROM points WHERE day BETWEEN @start AND @end
                            AND ((@metric='rest' AND metric='heart.rest' AND unit='bpm') OR
                                 (@metric='hrv' AND metric='hrv.night' AND unit='ms'))
                        ), unique_days AS (
                            SELECT day,(array_agg(source_id))[1] AS source,max(v)::float8 AS value
                            FROM readings GROUP BY day HAVING count(*)=1
                        )
                        SELECT source,value FROM (SELECT @start::date + i AS day FROM generate_series(0,@end::date-@start::date) i) d
                        LEFT JOIN unique_days u USING(day) ORDER BY d.day
                        """,
                        new
                        {
                            metric,
                            start = from.AddDays(-Lookback),
                            end,
                        }
                    )
                ).ToArray();
                int low = 0,
                    high = 0,
                    typical = 0,
                    missing = 0,
                    insufficient = 0,
                    constant = 0;
                for (int i = Lookback; i < readings.Length; i++)
                {
                    var today = readings[i];
                    if (today.Value is not double value)
                    {
                        missing++;
                        continue;
                    }
                    var previous = readings[(i - Lookback)..i]
                        .Where(r => r.Source == today.Source)
                        .Select(r => r.Value)
                        .OfType<double>()
                        .ToArray();
                    if (previous.Length < MinimumReference)
                    {
                        insufficient++;
                        continue;
                    }
                    var median = Statistics.Median(previous);
                    var mad = Statistics.Median(
                        previous.Select(v => Math.Abs(v - median)).ToArray()
                    );
                    if (mad == 0)
                    {
                        constant++;
                        continue;
                    }
                    var z = .67448975 * (value - median) / mad;
                    if (z > Threshold)
                        high++;
                    else if (z < -Threshold)
                        low++;
                    else
                        typical++;
                }
                return Results.Ok(
                    new
                    {
                        method = "rolling-source-mad-v1",
                        metric,
                        zone = zone.Id,
                        from,
                        end,
                        days,
                        lookback = Lookback,
                        minimumReference = MinimumReference,
                        threshold = Threshold,
                        high,
                        low,
                        typical,
                        missing,
                        insufficient,
                        zeroMad = constant,
                    }
                );
            }
        );
    }
}
