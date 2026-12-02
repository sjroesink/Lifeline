using System.Diagnostics;
using Dapper;
using Npgsql;

static class Benchmark
{
    internal static async Task Run(
        NpgsqlConnection c,
        HttpClient client,
        Guid garmin,
        Guid ha,
        DateOnly today
    )
    {
        const int days = 1826;
        await c.ExecuteAsync(
            """
            INSERT INTO nights(source_id,day,seconds,start_at,end_at)
            SELECT @garmin,CAST(@today AS date)-d,25000+d%1600,
              (CAST(@today AS date)-d)::timestamp AT TIME ZONE 'UTC'-interval '2 hours',
              (CAST(@today AS date)-d)::timestamp AT TIME ZONE 'UTC'+interval '5 hours'
            FROM generate_series(0,@days-1) d ON CONFLICT DO NOTHING
            """,
            new
            {
                garmin,
                today,
                days,
            }
        );
        await c.ExecuteAsync(
            """
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT @ha,'history',CAST(@today AS date)-d,CASE WHEN m=1 THEN 'environment' ELSE 'sensor.'||m END,
              (CAST(@today AS date)-d)::timestamp AT TIME ZONE 'UTC'+n*interval '5 minutes',
              18+(n%40)*0.1,'°C'
            FROM generate_series(0,@days-1) d CROSS JOIN generate_series(0,287) n CROSS JOIN generate_series(1,20) m
            ON CONFLICT DO NOTHING
            """,
            new
            {
                ha,
                today,
                days,
            },
            commandTimeout: 900
        );
        await c.ExecuteAsync(
            """
            INSERT INTO source_windows(source_id,dataset,day,record_count)
            SELECT @ha,'history',CAST(@today AS date)-d,288 FROM generate_series(0,@days-1) d
            ON CONFLICT DO NOTHING;
            ANALYZE points; ANALYZE nights; ANALYZE source_windows;
            """,
            new
            {
                ha,
                today,
                days,
            },
            commandTimeout: 120
        );
        var count = await c.ExecuteScalarAsync<long>("SELECT count(*) FROM points");
        var size = await c.ExecuteScalarAsync<string>(
            "SELECT pg_size_pretty(pg_total_relation_size('points'))"
        );
        Console.WriteLine($"Benchmark: {count:N0} points, {size} including indexes.");
        foreach (
            var route in new[]
            {
                "days/" + today.ToString("yyyy-MM-dd"),
                "trends?end=" + today.ToString("yyyy-MM-dd") + "&days=365",
            }
        )
        {
            var times = new List<double>();
            for (int i = 0; i < 21; i++)
            {
                var watch = Stopwatch.StartNew();
                (await client.GetAsync(route)).EnsureSuccessStatusCode();
                if (i > 0)
                    times.Add(watch.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            Console.WriteLine(
                route + " p95 (warm, 20 samples): " + times[18].ToString("F1") + " ms"
            );
        }
    }
}
