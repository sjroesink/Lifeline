using System.Net;
using System.Net.Http.Json;
using Dapper;
using Life;
using Npgsql;

internal static class ThresholdChecks
{
    const string Path = "analyses/threshold";

    internal static async Task Run(HttpClient owner, NpgsqlConnection sql, Guid ha, Guid garmin)
    {
        await sql.ExecuteAsync("""
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,state,unit) VALUES
                (@ha,'history','2008-10-25','fixture.threshold','2008-10-25T02:12+02',900,NULL,'ppm'),
                (@ha,'history','2008-10-25','fixture.threshold','2008-10-25T02:20+02',1100,NULL,'ppm'),
                (@ha,'history','2008-10-26','fixture.threshold','2008-10-26T02:15+02',1200,NULL,'ppm'),
                (@ha,'history','2008-10-26','fixture.threshold','2008-10-26T02:15+01',800,NULL,'ppm'),
                (@ha,'history','2008-10-27','fixture.threshold','2008-10-27T02:15+01',NULL,'unavailable','ppm'),
                (@ha,'history','2008-10-27','fixture.threshold','2008-10-27T02:20+01','NaN',NULL,'ppm'),
                (@ha,'history','2008-10-28','fixture.threshold','2008-10-28T02:15+01',2000,NULL,'ppm'),
                (@garmin,'daily','2008-10-25','fixture.threshold','2008-10-25T02:15+02',4,NULL,''),
                (@ha,'history','2008-10-26','fixture.threshold','2008-10-26T02:30+01',1900,NULL,'ppm'),
                (@ha,'history','2008-10-26','fixture.threshold','2008-10-27T02:10+01',1800,NULL,'ppm');
            INSERT INTO excluded_days(source_id,day) VALUES(@ha,'2008-10-28');
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash,deleted)
            SELECT gen_random_uuid(),type,version,at,now(),'Europe/Amsterdam',value::jsonb,'fixture',removed FROM (VALUES
                ('coffee',1,'2008-10-25T23:15+02'::timestamptz,'{"cups":0.1}',false),
                ('coffee',1,'2008-10-25T23:45+02','{"cups":0.2}',false),
                ('coffee',1,'2008-10-25T23:50+02','{"cups":20}',true),
                ('coffee',1,'2008-10-26T04:30+01','{"cups":7}',false),
                ('coffee',1,'2008-10-26T05:10+01','{}',false),
                ('energy',1,'2008-10-26T07:20+01','{"score":2}',false),
                ('energy',2,'2008-10-26T07:30+01','{"score":4}',false)
            ) e(type,version,at,value,removed);
            """, new { ha, garmin });
        var first = new DateOnly(2008, 10, 25);
        var axis = new ThresholdSeries(ha, "history", "fixture.threshold", "ppm");
        var request = new ThresholdRequest(first, first.AddDays(4), "above", "1000", "any", Series: axis,
            FromClock: "02:10", UntilClock: "02:30");

        async Task<ThresholdResult> Report(ThresholdRequest input)
        {
            using var response = await owner.PostAsJsonAsync(Path, input);
            response.EnsureSuccessStatusCode();
            if (response.Headers.CacheControl?.NoStore != true)
                throw new Exception("Threshold reports must remain private and uncached.");
            return (await response.Content.ReadFromJsonAsync<ThresholdResult>())!;
        }

        var any = await Report(request);
        if (any.MatchingDays != 2 || any.OtherDays != 0 || any.MissingDays != 2 || any.ExcludedDays != 1
            || any.Days[1] != new ThresholdDay(first.AddDays(1), "match", "1200", 2, 2)
            || any.Days[2] != new ThresholdDay(first.AddDays(2), "missing", null, 2, 0)
            || any.Days[3] != new ThresholdDay(first.AddDays(3), "excluded", null, 0, 0)
            || any.Days[4] != new ThresholdDay(first.AddDays(4), "missing", null, 0, 0))
            throw new Exception("Threshold reports must retain repeated clock readings, distinguish missing data and exclude erased days.");
        var exactMean = await Report(request with { Aggregation = "mean" });
        var median = await Report(request with { Aggregation = "median", Direction = "atOrAbove" });
        var low = await Report(request with { Limit = "800", Direction = "atOrBelow" });
        if (exactMean.OtherDays != 2 || median.MatchingDays != 2 || median.Days[1].Value != "1000"
            || low.MatchingDays != 1 || low.Days[1].Value != "800")
            throw new Exception("Each day is compared once using the requested calculation and exact inclusivity.");

        var coffee = new ThresholdJournal("coffee", 1, "cups");
        var journal = request with { Series = null, Journal = coffee, Aggregation = "sum", Direction = "atOrAbove",
            Limit = "0.3", FromClock = "22:00", UntilClock = "07:00" };
        var sums = await Report(journal);
        if (sums.MatchingDays != 1 || sums.Days[0].Value != "0.3" || sums.ExcludedDays != 0
            || sums.Days[1] != new ThresholdDay(first.AddDays(1), "missing", null, 2, 1))
            throw new Exception("Journal totals must preserve decimal amounts, omit deleted rows and require amounts for every selected entry.");
        var ratings = await Report(journal with { Journal = new ThresholdJournal("energy", 2, "score"), Aggregation = "median",
            FromClock = null, UntilClock = null, Limit = "3" });
        if (ratings.Unit != "score" || ratings.MatchingDays != 1 || ratings.Days[1].Value != "3" || ratings.Days[1].Numeric != 2)
            throw new Exception("Compatible journal score versions contribute equally to a daily median.");

        foreach (var invalid in new[]
        {
            request with { Journal = coffee }, request with { Limit = "1,000" }, request with { Aggregation = "sum" },
            request with { Series = new ThresholdSeries(garmin, "daily", "fixture.threshold", "") },
            request with { To = first.AddDays(366) }, journal with { Journal = new ThresholdJournal("energy", 2, "score") },
        })
            if ((await owner.PostAsJsonAsync(Path, invalid)).StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Threshold queries reject ambiguous inputs, oversized ranges and unsupported clock or calculation choices.");
        if ((await owner.PostAsJsonAsync(Path, request with { Series = axis with { Unit = "°C" } })).StatusCode != HttpStatusCode.NotFound)
            throw new Exception("Threshold comparisons must use the exact series unit.");
        Console.WriteLine("OK threshold counts, exact decimal totals, clock windows, source erasure and compatible journal fields");
    }
}
