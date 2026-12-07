using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Life;
using Npgsql;

static class JournalAnalysisChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql, Guid garmin, Guid ha)
    {
        await sql.ExecuteAsync(
            """
            WITH dates AS (SELECT date '2024-03-26'+i AS day FROM generate_series(0,12) i)
            INSERT INTO nights(source_id,day,start_at,end_at,seconds)
            SELECT @garmin,day,(day+time '00:45') AT TIME ZONE 'Europe/Amsterdam',
                (day+time '07:00') AT TIME ZONE 'Europe/Amsterdam',22000 FROM dates;
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT CASE WHEN i=12 THEN @ha ELSE @garmin END,'hrv',day,'hrv.night',day::timestamp AT TIME ZONE 'UTC',
                CASE WHEN i<=5 THEN 40 ELSE 55 END,'ms'
            FROM (SELECT i,date '2024-03-26'+i AS day FROM generate_series(1,12) i) d;
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            SELECT gen_random_uuid(),'alcohol',1,(date '2024-03-26'+i+time '00:30') AT TIME ZONE 'Europe/Amsterdam',now(),
                'Europe/Amsterdam',jsonb_build_object('glasses',i),'fixture' FROM generate_series(1,5) i;
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            SELECT gen_random_uuid(),'complete',1,now(),now(),'Europe/Amsterdam',
                jsonb_build_object('day',to_char(date '2024-03-26'+i,'YYYY-MM-DD')),'fixture' FROM generate_series(5,10) i;
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash) VALUES
                (gen_random_uuid(),'alcohol',1,'2024-04-03T00:30+02',now(),'Europe/Amsterdam','{"glasses":2,"abv":0}','fixture'),
                (gen_random_uuid(),'alcohol',1,'2024-04-04T00:45+02',now(),'Europe/Amsterdam','{"glasses":2}','fixture'),
                (gen_random_uuid(),'journal.illness',1,'2024-03-30T06:00+01',now(),'Europe/Amsterdam',
                    '{"last_day":"2024-03-30","note":"Fixture private illness note"}','alcohol-illness-fixture');
            """,
            new { garmin, ha }
        );
        const string alcohol = "analyses/alcohol-hrv?end=2024-04-10&days=15";
        var report = await api.GetFromJsonAsync<JsonElement>(alcohol);
        int Count(string key) => report.GetProperty(key).GetInt32();
        if (
            Count("exposed") != 5
            || Count("unexposed") != 5
            || Count("unknownExposure") != 1
            || Count("missingHrv") != 1
            || Count("missingNight") != 3
            || report.GetProperty("differenceMs").GetDouble() != -15
            || report.GetProperty("medianLoggedGlasses").GetDouble() != 3
        )
            throw new Exception(
                "Unexpected next-night HRV groups, coverage, dose or median difference."
            );
        var detailed = (await api.GetFromJsonAsync<AlcoholHrvReport>(alcohol))!;
        var byDay = detailed.Nights.ToDictionary(n => n.Day);
        if (detailed.Nights.Length != 15 || detailed.Nights[0].Day != new DateOnly(2024, 4, 10)
            || byDay[new(2024, 3, 31)] != new AlcoholHrvNight(new(2024, 3, 31), "with", 40, 5, true)
            || byDay[new(2024, 4, 1)] != new AlcoholHrvNight(new(2024, 4, 1), "without", 55, null, false)
            || byDay[new(2024, 4, 10)] != new AlcoholHrvNight(new(2024, 4, 10), "unaligned", null, null, false)
            || detailed.Nights.Count(n => n.RecordedIllness) != 2
            || detailed.WithoutRecordedIllness != new AlcoholHrvGroups(3, 5, 40, 55, null)
            || report.GetRawText().Contains("Fixture private illness note", StringComparison.Ordinal))
            throw new Exception("Dated HRV evidence must use report calendar illness overlap and recompute coverage without exposing notes.");
        await sql.ExecuteAsync("UPDATE entries SET deleted=true WHERE original_hash='alcohol-illness-fixture'");
        detailed = (await api.GetFromJsonAsync<AlcoholHrvReport>(alcohol))!;
        if (detailed.Nights.Any(n => n.RecordedIllness) || detailed.WithoutRecordedIllness.DifferenceMs != -15)
            throw new Exception("A deleted illness entry must leave both alcohol groups and the sensitivity comparison intact.");
        await sql.ExecuteAsync(
            "UPDATE entries SET deleted=true WHERE type='alcohol' AND observed_at='2024-03-31T00:30+01'"
        );
        report = await api.GetFromJsonAsync<JsonElement>(alcohol);
        if (
            Count("exposed") != 4
            || report.GetProperty("differenceMs").ValueKind != JsonValueKind.Null
        )
            throw new Exception(
                "A removed drink must change the matched night and the reporting threshold."
            );
        Console.WriteLine(
            "OK alcohol and HRV use the next sleep, local complete days, matched source, logged amounts and corrected entries"
        );

        await sql.ExecuteAsync(
            """
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash,deleted)
            SELECT gen_random_uuid(),'energy',1,at,now(),'Europe/Amsterdam',jsonb_build_object('score',score),'fixture',removed FROM
            (VALUES ('2024-03-25T05:00Z'::timestamptz,1,false),('2024-03-25T08:00Z',1,false),('2024-03-25T19:00Z',1,false),
                ('2024-03-31T22:15Z',5,false),('2024-04-02T10:00Z',4,true)) item(at,score,removed);
            """
        );
        const string energy = "analyses/energy-weekdays?end=2024-04-07&days=14";
        var rows = await api.GetFromJsonAsync<JsonElement[]>(energy);
        var monday = rows![0];
        if (
            rows.Length != 7
            || monday.GetProperty("weekday").GetInt32() != 1
            || monday.GetProperty("possible").GetInt32() != 2
            || monday.GetProperty("reported").GetInt32() != 2
            || monday.GetProperty("readings").GetInt32() != 4
            || monday.GetProperty("median").GetDouble() != 3
            || rows[1].GetProperty("median").ValueKind != JsonValueKind.Null
        )
            throw new Exception(
                "Weekday scores must weight each reported local day equally and retain missing days."
            );
        var morning = (await api.GetFromJsonAsync<JsonElement[]>(energy + "&band=morning"))![0];
        if (
            morning.GetProperty("reported").GetInt32() != 1
            || morning.GetProperty("readings").GetInt32() != 2
            || morning.GetProperty("median").GetDouble() != 1
            || (await api.GetAsync(energy + "&band=invalid")).StatusCode
                != HttpStatusCode.BadRequest
        )
            throw new Exception("Time-of-day filtering must respect the local clock.");
        Console.WriteLine(
            "OK weekday energy compares local day medians, coverage and time of day across the spring clock change"
        );
        await CheckCoffeeEnergy(api, sql);
        await sql.ExecuteAsync(
            """
            UPDATE nights SET score=83,seconds=18000 WHERE source_id=@garmin AND day BETWEEN '2024-03-30' AND '2024-03-31';
            INSERT INTO source_windows(source_id,dataset,day,record_count)
            VALUES(@ha,'history','2024-03-30',2),(@ha,'history','2024-03-31',2);
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,state,unit) VALUES
                (@ha,'history','2024-03-30','environment','2024-03-30T00:45+01',18,'18','°C'),
                (@ha,'history','2024-03-30','environment','2024-03-30T02:00+01',NULL,'unavailable','°C'),
                (@ha,'history','2024-03-31','environment','2024-03-31T00:45+01',16,'16','°C'),
                (@ha,'history','2024-03-31','environment','2024-03-31T03:00+02',68,'68','°F');
            """,
            new { garmin, ha }
        );
        var path = "analyses/bedroom-temperature?end=2024-04-01&days=3&source=" + ha;
        var temperature = await api.GetFromJsonAsync<JsonElement>(path + "&outcome=score");
        var bins = temperature.GetProperty("bins");
        if (
            bins.GetArrayLength() != 1
            || bins[0].GetProperty("lowerC").GetInt32() != 19
            || bins[0].GetProperty("meanCoverage").GetDouble() != 1
            || bins[0].GetProperty("nights").GetInt32() != 1
            || bins[0].GetProperty("mean").GetDouble() != 83
            || temperature.GetProperty("insufficientCoverage").GetInt32() != 1
            || temperature.GetProperty("missingOutcome").GetInt32() != 1
        )
            throw new Exception(
                "Temperature bands must combine time-weighted units and exclude incomplete sensor or outcome coverage."
            );
        var duration = await api.GetFromJsonAsync<JsonElement>(path + "&outcome=minutes");
        if (
            duration.GetProperty("bins")[0].GetProperty("mean").GetDouble() != 300
            || (
                await api.GetAsync(
                    $"analyses/bedroom-temperature?end=2024-04-01&days=3&source={garmin}&outcome=score"
                )
            ).StatusCode != HttpStatusCode.NotFound
        )
            throw new Exception(
                "Bedroom reports require an explicit Home Assistant sensor and the requested outcome."
            );
        Console.WriteLine(
            "OK bedroom reports use real sleep duration, Fahrenheit conversion, sensor gaps and same-night sleep outcomes across DST"
        );
    }

    static async Task CheckCoffeeEnergy(HttpClient api, NpgsqlConnection sql)
    {
        await sql.ExecuteAsync("""
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash,deleted)
            SELECT gen_random_uuid(),'coffee',1,at,now(),'Europe/Amsterdam',
                jsonb_build_object('cups',1,'kind',@decaf::text),'fixture',removed FROM (VALUES
                ('2023-10-28T21:50Z'::timestamptz,false),('2023-10-29T02:10+02',false),('2023-10-29T01:25Z',false),
                ('2023-10-30T06:00Z',false),('2023-10-30T13:59Z',true),('2023-10-30T14:02Z',false)
            ) item(at,removed);
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash,deleted)
            SELECT gen_random_uuid(),'energy',version,at,now(),'Europe/Amsterdam',jsonb_build_object('score',score),'fixture',removed
            FROM (VALUES
                ('2023-10-28T22:05Z'::timestamptz,1,1,false),('2023-10-29T02:10+01',2,4,false),
                ('2023-10-29T01:20Z',2,4,false),('2023-10-29T01:25Z',2,5,false),('2023-10-29T01:35Z',2,1,false),
                ('2023-10-30T06:29Z',1,5,false),('2023-10-30T06:30Z',2,2,false),('2023-10-30T08:00Z',2,2,false),
                ('2023-10-30T10:00Z',2,3,false),('2023-10-30T14:00Z',2,3,false),('2023-10-30T14:01Z',2,4,false),
                ('2023-10-31T09:00Z',2,1,true)
            ) item(at,version,score,removed);
            """, new { decaf = JournalLabels.Get("Decaffeinated") });
        const string path = "analyses/coffee-energy?end=2023-10-31&days=3";
        async Task<CoffeeEnergyReport> Read(string query = "") =>
            (await api.GetFromJsonAsync<CoffeeEnergyReport>(path + query))!;
        var report = await Read();
        if (report.From != new DateOnly(2023, 10, 29) || report.CalendarDays != 3 || report.CheckIns != 11 ||
            report.Matched != 9 || report.SameTime != 1 || report.NoRecordedCoffee != 1 || report.MaxLagMinutes != 480 ||
            report.MedianDailyDelayMinutes != 78.75 ||
            !report.Groups.SequenceEqual([new(0, 30, 2, 3, 3), new(30, 120, 2, 3, 3), new(120, 240, 1, 1, 2), new(240, 480, 1, 2, 3)]) ||
            !report.Days.SequenceEqual([new(new(2023, 10, 29), 5, 4, 1, 0, 37.5), new(new(2023, 10, 30), 6, 5, 0, 1, 120)]))
            throw new Exception("Coffee and energy pairs must use elapsed time, latest coffee, exact band boundaries and equal day weighting.");
        var night = await Read("&band=night");
        var evening = await Read("&band=evening");
        if (night.CheckIns != 5 || night.Days.Single() != report.Days[0] || evening.Days.Count != 0 ||
            evening.Groups.Any(group => group.MedianScore != null) ||
            (await api.GetAsync(path + "&band=invalid")).StatusCode != HttpStatusCode.BadRequest ||
            (await api.GetAsync("analyses/coffee-energy?end=2023-10-31&days=367")).StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("Coffee timing filters must use the installation clock and retain honest empty coverage.");
        await sql.ExecuteAsync("""
            UPDATE entries SET observed_at='2023-10-29T00:40Z'
            WHERE NOT deleted AND type='coffee' AND observed_at='2023-10-29T00:10Z'
            """);
        if ((await Read()).Days[0].MedianDelayMinutes != 22.5)
            throw new Exception("Changing the observed coffee time must recompute the report.");
        Console.WriteLine("OK coffee and energy timing over midnight, repeated local time, missing logs, time ties and daily weighting");
    }
}
