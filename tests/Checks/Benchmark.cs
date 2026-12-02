using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Npgsql;

static class Benchmark
{
    const int Days = 1826;
    const int Samples = 20;
    const string ImportEntity = "sensor.benchmark_import";

    internal static async Task Run(
        NpgsqlConnection c,
        HttpClient client,
        Guid garmin,
        string protectedKey,
        DateOnly today
    )
    {
        var zone = "Europe/Amsterdam";
        var sensors = Enumerable.Range(1, 20).Select(_ => Guid.NewGuid()).ToArray();
        var args = new
        {
            garmin,
            today,
            days = Days,
            sensors,
            zone,
        };
        Console.WriteLine(
            "Preparing five years of five-minute measurements from 20 independent sensors."
        );
        await c.ExecuteAsync(
            """
            INSERT INTO sources(id,kind,label,base_url,secret,entity,interval_minutes,start_day,backfill_day,paused)
            SELECT id,'ha','Benchmark room '||i,'http://fixture.invalid','','sensor.benchmark_'||i,5,
                   CAST(@today AS date)-@days+1,CAST(@today AS date)-@days+1,true
            FROM unnest(CAST(@sensors AS uuid[])) WITH ORDINALITY AS s(id,i);
            INSERT INTO nights(source_id,day,seconds,start_at,end_at)
            SELECT @garmin,CAST(@today AS date)-d,25000+d%1600,
              (CAST(@today AS date)-d+time '00:00') AT TIME ZONE @zone - interval '2 hours',
              (CAST(@today AS date)-d+time '05:00') AT TIME ZONE @zone
            FROM generate_series(0,@days-1) d ON CONFLICT DO NOTHING;
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT @garmin,'hrv',CAST(@today AS date)-d,'hrv.night',
                   (CAST(@today AS date)-d+time '05:00') AT TIME ZONE @zone,40+d%20,'ms'
            FROM generate_series(0,@days-1) d ON CONFLICT DO NOTHING;
            """,
            args
        );
        await c.ExecuteAsync(
            """
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT id,'history',(stamp AT TIME ZONE @zone)::date,'environment',stamp,
                   18+(i%5)*0.4+extract(hour FROM stamp AT TIME ZONE @zone)*0.05,'°C'
            FROM unnest(CAST(@sensors AS uuid[])) WITH ORDINALITY AS s(id,i)
            CROSS JOIN generate_series((CAST(@today AS date)-@days+1)::timestamp AT TIME ZONE @zone,
                (CAST(@today AS date)+1)::timestamp AT TIME ZONE @zone - interval '5 minutes',
                interval '5 minutes') stamp;
            """,
            args,
            commandTimeout: 900
        );
        await c.ExecuteAsync(
            """
            INSERT INTO source_windows(source_id,dataset,day,record_count)
            SELECT id,'history',day,extract(epoch FROM
                ((day+1)::timestamp AT TIME ZONE @zone - (day::timestamp AT TIME ZONE @zone)))/300
            FROM unnest(CAST(@sensors AS uuid[])) id CROSS JOIN
                (SELECT CAST(@today AS date)-d AS day FROM generate_series(0,@days-1) d) dates;
            ANALYZE sources; ANALYZE points; ANALYZE nights; ANALYZE source_windows;
            """,
            args,
            commandTimeout: 120
        );
        var count = await c.ExecuteScalarAsync<long>("SELECT count(*) FROM points");
        var bytes = await c.ExecuteScalarAsync<long>("SELECT pg_total_relation_size('points')");
        Console.WriteLine(
            $"Benchmark: {count:N0} points, {bytes:N0} bytes including indexes ({(double)bytes / count:F1} bytes/point)."
        );

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var mock = builder.Build();
        mock.MapGet("/api/history/period/{from}", (string from, HttpRequest request) =>
        {
            if (request.Query["filter_entity_id"] != ImportEntity)
                return Results.BadRequest();
            var start = DateTimeOffset.Parse(from, CultureInfo.InvariantCulture);
            var end = DateTimeOffset.Parse(
                request.Query["end_time"].ToString(),
                CultureInfo.InvariantCulture
            );
            var states = Enumerable
                .Range(0, (int)(end - start).TotalMinutes / 5)
                .Select(n => new
                {
                    entity_id = ImportEntity,
                    state = (18 + n % 6).ToString(CultureInfo.InvariantCulture),
                    last_updated = start.AddMinutes(n * 5),
                    attributes = new { unit_of_measurement = "°C" },
                });
            return Results.Ok(new[] { states });
        });
        await mock.StartAsync();
        var source = Guid.NewGuid();
        await c.ExecuteAsync(
            """
            INSERT INTO sources(id,kind,label,base_url,secret,entity,interval_minutes,start_day,backfill_day)
            VALUES(@source,'ha','Active import',@url,@protectedKey,@entity,360,CAST(@today AS date)-364,CAST(@today AS date)-364)
            """,
            new
            {
                source,
                url = mock.Urls.Single(),
                protectedKey,
                entity = ImportEntity,
                today,
            }
        );
        async Task<int> CompletedDays() =>
            await c.ExecuteScalarAsync<int>(
                "SELECT count(*) FROM source_windows WHERE source_id=@source AND dataset='history' AND record_count>0",
                new { source }
            );
        var deadline = Stopwatch.StartNew();
        while (await CompletedDays() == 0)
        {
            if (deadline.Elapsed > TimeSpan.FromSeconds(60))
                throw new Exception("The benchmark import did not produce its first window.");
            await Task.Delay(250);
        }

        foreach (var isTrend in new[] { false, true })
        {
            var initial = await CompletedDays();
            var times = new List<double>();
            for (int i = 0; i <= Samples; i++)
            {
                var end = today.AddDays(-1 - i).ToString("yyyy-MM-dd");
                var route = isTrend ? $"trends?end={end}&days=365" : $"days/{end}";
                var watch = Stopwatch.StartNew();
                using var response = await client.GetAsync(route);
                var elapsed = watch.Elapsed.TotalMilliseconds;
                response.EnsureSuccessStatusCode();
                var report = await response.Content.ReadFromJsonAsync<JsonElement>();
                if (
                    isTrend
                        ? report.GetArrayLength() != 365
                        : report.GetProperty("environment").GetArrayLength() < sensors.Length
                )
                    throw new Exception("The benchmark report did not cover the expected history.");
                if (i > 0)
                    times.Add(elapsed);
                await Task.Delay(500);
            }
            var completed = await CompletedDays() - initial;
            if (completed < 2)
                throw new Exception("Insufficient committed sync windows during the timed reads.");
            times.Sort();
            var p95 = times[(int)Math.Ceiling(0.95 * times.Count) - 1];
            Console.WriteLine(
                $"{(isTrend ? "365-day trend" : "Day overview")} p95: {p95:F1} ms ({Samples} warm requests; {completed} concurrent source windows committed)."
            );
            if (p95 >= (isTrend ? 3000 : 2000))
                throw new Exception("The response time exceeded the roadmap target.");
        }
        var temperatureTimer = Stopwatch.StartNew();
        var temperature = await client.GetFromJsonAsync<JsonElement>(
            $"analyses/bedroom-temperature?end={today.AddDays(-1):yyyy-MM-dd}&days=365&source={sensors[0]}&outcome=minutes"
        );
        var matched = temperature
            .GetProperty("bins")
            .EnumerateArray()
            .Sum(bin => bin.GetProperty("nights").GetInt32());
        if (matched < 300)
            throw new Exception(
                "The selected sensor did not produce the expected year of matched nights."
            );
        Console.WriteLine(
            $"Bedroom temperature (365 days, {matched} paired nights): {temperatureTimer.Elapsed.TotalMilliseconds:F1} ms."
        );
    }
}
