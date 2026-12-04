using System.Net;
using System.Net.Http.Json;
using Dapper;
using Life;
using Npgsql;

static class CaffeineSleepChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql, Guid source)
    {
        await sql.ExecuteAsync("""
            INSERT INTO nights(source_id,day,start_at,seconds,score)
            SELECT @source,d::date,(d+interval '22 hours') AT TIME ZONE @zone,
                CASE WHEN i=1 THEN NULL ELSE 25200 END,
                CASE WHEN i<=5 THEN 65 WHEN i<=10 THEN 80 WHEN i=11 THEN 0 END
            FROM generate_series(1,12) i CROSS JOIN LATERAL (SELECT timestamp '2003-05-01'+(i-1)*interval '1 day' AS d) dates;
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            SELECT gen_random_uuid(),'complete',1,d AT TIME ZONE @zone,now(),@zone,
                jsonb_build_object('day',d::date),'fixture'
            FROM generate_series(timestamp '2003-05-01',timestamp '2003-05-10',interval '1 day') d;
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            SELECT gen_random_uuid(),'caffeine',1,
                (d+CASE WHEN d::date<date '2003-05-06' THEN interval '13 hours' ELSE interval '12 hours 30 minutes' END)
                AT TIME ZONE @zone,now(),@zone,'{"mg":40}','fixture'
            FROM generate_series(timestamp '2003-05-01',timestamp '2003-05-10',interval '1 day') d;
            INSERT INTO nights(source_id,day,start_at,score)
            VALUES (@source,'2003-03-30','2003-03-30T20:00Z',70),(@source,'2003-10-26','2003-10-26T21:00Z',70),
                (@source,'2004-10-31','2004-10-31T01:10Z',70),(@source,'2003-05-20','2003-05-20T00:10Z',72);
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            SELECT gen_random_uuid(),'caffeine',1,start_at-interval '60 minutes',now(),@zone,'{"mg":40}','fixture'
            FROM nights WHERE source_id=@source AND day IN ('2003-03-30','2003-10-26','2004-10-31');
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            VALUES (gen_random_uuid(),'complete',1,now(),now(),@zone,'{"day":"2003-05-19"}','fixture'),
                (gen_random_uuid(),'complete',1,now(),now(),'America/New_York','{"day":"2003-05-20"}','fixture');
            """, new { source, zone = "Europe/Amsterdam" });
        const string range = "analyses/compare?end=2003-05-12&days=12";
        async Task<CaffeineReport> Read(string path) => (await api.GetFromJsonAsync<CaffeineReport>(path))!;
        async Task<CaffeineNight[]> Nights(string path) =>
            (await api.GetFromJsonAsync<CaffeineNight[]>(path.Replace("compare?", "compare/nights?")))!;
        var score = await Read(range + "&outcome=score&cutoff=12:30");
        var duration = await Read(range + "&outcome=duration&cutoff=12:30");
        var legacy = await Read(range);
        if (score.Difference != -15 || score.DifferenceMinutes != null || score.Unit != "points"
            || score.DaysWithoutOutcome != 1 || score.Groups.Single(g => g.Exposure == "late").Count != 5
            || score.Groups.Single(g => g.Exposure == "without").Count != 5
            || score.Groups.Single(g => g.Exposure == "unknown").Median != 0
            || duration.DifferenceMinutes != null || duration.Groups.Single(g => g.Exposure == "late").Count != 4
            || legacy.Cutoff != "14:00" || legacy.Unit != "s" || legacy.Groups.Any(g => g.Exposure == "late"))
            throw new Exception("Caffeine comparison must respect boundaries, outcome-specific coverage and the five-night threshold.");
        var nights = await Nights(range + "&outcome=score&cutoff=12:30");
        if (nights.Length != 12 || nights[0].Day != new DateOnly(2003,5,12) || nights[0].Value != null
            || nights[1].Value != 0 || nights[1].Reason != "incompleteDiary"
            || score.Groups.Any(g => nights.Count(n => n.Exposure == g.Exposure && n.Value != null) != g.Count))
            throw new Exception("Night details must reconcile with the aggregate, including missing outcomes and measured zero.");
        foreach (var day in new[] { "2003-03-30", "2003-10-26", "2004-10-31" })
        {
            var transition = await Read($"analyses/compare?end={day}&days=1&outcome=score&cutoff=02:30");
            var detail = (await Nights($"analyses/compare?end={day}&days=1&outcome=score&cutoff=02:30")).Single();
            if (transition.Groups.Single().Exposure != "unknown" || detail.Reason != "uncertainCutoff")
                throw new Exception("A skipped or repeated cutoff must leave exposure unknown.");
        }
        const string overnight = "analyses/compare?end=2003-05-20&days=1&outcome=score&cutoff=12:30";
        if ((await Read(overnight)).Groups.Single().Exposure != "unknown" || (await Nights(overnight)).Single().Reason != "incompleteDiary")
            throw new Exception("A late bedtime needs complete diaries on both dates in the report zone.");
        await sql.ExecuteAsync("""
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            VALUES (gen_random_uuid(),'complete',1,now(),now(),'Europe/Amsterdam','{"day":"2003-05-20"}','fixture'),
                (gen_random_uuid(),'caffeine',1,'2003-05-20T00:10Z',now(),'Europe/Amsterdam','{"mg":40}','fixture')
            """);
        if ((await Read(overnight)).Groups.Single().Exposure != "without")
            throw new Exception("An entry at bedtime must stay outside the completed waking window.");
        await sql.ExecuteAsync("""
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            VALUES(gen_random_uuid(),'coffee',1,'2003-05-19T13:00Z',now(),'Europe/Amsterdam',
                jsonb_build_object('kind',@kind::text),'fixture')
            """, new { kind = JournalLabels.Get("Unknown") });
        if ((await Nights(overnight)).Single().Reason != "unknownDrink")
            throw new Exception("An unspecified coffee must remain distinct from an incomplete diary.");
        foreach (var query in new[] { "&outcome=mood", "&cutoff=24:00", "&cutoff=12:60" })
            if ((await api.GetAsync(range + query)).StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Unsupported caffeine report parameters must be rejected.");
        Console.WriteLine("OK caffeine cutoff, DST, separate sleep score and duration coverage, actual zero and threshold");
    }
}
