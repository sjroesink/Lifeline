using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Life;
using Npgsql;

static class TrainingRecoveryChecks
{
    internal static async Task Run(
        HttpClient api,
        NpgsqlConnection sql,
        NpgsqlDataSource db,
        Guid garmin
    )
    {
        var id = Guid.NewGuid();
        var source = new SourceRow(id, "garmin-extra", "", "", "activities", 60, 0);
        var first = new DateOnly(2017, 3, 25);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Amsterdam");
        var parameters = new
        {
            id,
            garmin,
            first,
            file = GarminFiles.SourceId,
        };
        await sql.ExecuteAsync(
            """
            INSERT INTO sources(id,kind,label,base_url,secret,entity,interval_minutes,start_day,backfill_day,paused)
            VALUES(@id,'garmin-extra','Fixture sessions','','','activities',60,@first,@first,true);
            INSERT INTO nights(source_id,day,start_at,end_at,seconds,score)
            SELECT @garmin,day,(day+time '00:45') AT TIME ZONE 'Europe/Amsterdam',
                (day+time '08:00') AT TIME ZONE 'Europe/Amsterdam',CASE WHEN i<=5 THEN 21600 ELSE 25200 END,80
            FROM (SELECT @first::date+i AS day,i FROM generate_series(0,10) i) d;
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT @garmin,'hrv',day,'hrv.night',day::timestamp AT TIME ZONE 'UTC',CASE WHEN i<=5 THEN 42 ELSE 49 END,'ms'
            FROM (SELECT @first::date+i AS day,i FROM generate_series(1,10) i) d;
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            SELECT gen_random_uuid(),'energy',1,(@first::date+i+at) AT TIME ZONE 'Europe/Amsterdam',now(),'Europe/Amsterdam',
                jsonb_build_object('score',score),'fixture' FROM generate_series(1,10) i
                CROSS JOIN (VALUES(time '07:00',1),(time '09:00',3),(time '12:00',5)) v(at,score);
            INSERT INTO source_windows(source_id,dataset,day,record_count) VALUES(@id,'activities',@first,0);
            """,
            parameters
        );
        async Task Store(DateOnly day, object[] sessions)
        {
            var midnight = Database.Midnight(day, zone);
            var list = await GarminExtra.Read(
                "activities",
                day.ToString("yyyy-MM-dd"),
                midnight,
                _ => Task.FromResult(JsonSerializer.SerializeToElement(sessions))
            );
            await using var tx = await sql.BeginTransactionAsync();
            await SyncWorker.Store(sql, tx, source, day, list);
            await tx.CommitAsync();
        }
        for (int i = 0; i <= 10; i++)
        {
            var day = first.AddDays(i);
            var at = TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(new TimeOnly(20, 45)), zone);
            object session = new
            {
                startTimeGMT = at,
                activityName = "Fixture run",
                duration = 1800,
                distance = 5000,
                activityTrainingLoad = 75,
            };
            await Store(day, i < 5 ? [session] : []);
        }
        // The same FIT session and API activity describe one workout.
        await sql.ExecuteAsync(
            """
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,state,unit)
            SELECT @file,'fit-v1',day,metric,observed_at,value,state,unit FROM points
            WHERE source_id=@id AND day=@first AND metric IN ('activity','activity.duration','activity.distance');
            """,
            parameters
        );
        const string path = "analyses/training-recovery?end=2017-04-04&days=10&metric=";
        Task<JsonElement> Read(string metric) => api.GetFromJsonAsync<JsonElement>(path + metric);
        var report = await Read("sleep");
        int Count(string key) => report.GetProperty(key).GetInt32();
        var night = report.GetProperty("nights")[0];
        if (
            Count("trained") != 5
            || Count("without") != 5
            || Count("missingNight") != 0
            || report.GetProperty("difference").GetDouble() != -60
            || night.GetProperty("sessions").GetInt32() != 1
            || night.GetProperty("minutes").GetDouble() != 30
            || night.GetProperty("load").GetDouble() != 75
            || night.GetProperty("hoursBeforeSleep").GetDouble() != 4
        )
            throw new Exception(
                "Match workouts once to the waking interval and retain duration, load and time before bed."
            );
        if (
            (await Read("hrv")).GetProperty("difference").GetDouble() != -7
            || (await Read("energy")).GetProperty("trainedMedian").GetDouble() != 4
            || (await Read("rest")).GetProperty("missingOutcome").GetInt32() != 10
            || (await Read("score")).GetProperty("trainedMedian").GetDouble() != 80
        )
            throw new Exception(
                "Recovery outcomes must use the following night, the same source, and energy after waking."
            );
        await sql.ExecuteAsync(
            """
            UPDATE points SET value=1 WHERE source_id=@file AND dataset='fit-v1' AND metric='activity.distance' AND day=@first;
            UPDATE source_windows SET received_at='2017-03-31T12:00+02'
                WHERE source_id=@id AND day='2017-03-31';
            UPDATE source_windows SET dataset='activities' WHERE source_id=@id AND day='2017-04-03';
            UPDATE nights SET start_at=null WHERE source_id=@garmin AND day='2017-03-27';
            """,
            parameters
        );
        report = await Read("sleep");
        if (
            Count("conflicting") != 1
            || Count("missingNight") != 2
            || Count("unknownExposure") != 3
            || report.GetProperty("difference").ValueKind != JsonValueKind.Null
        )
            throw new Exception(
                "Reject conflicting duplicates, incomplete sleep, early imports, legacy lists and sparse groups."
            );
        await Store(first.AddDays(4), []);
        if (
            await sql.ExecuteScalarAsync<int>(
                "SELECT count(*) FROM points WHERE source_id=@id AND day=@day",
                new { id, day = first.AddDays(4) }
            ) != 0
        )
            throw new Exception("A complete corrected empty list must remove stale sessions.");
        foreach (
            var invalid in new[]
            {
                "null",
                "[{}]",
                "[{\"startTimeGMT\":\"2017-03-25T12:00Z\"},{\"startTimeGMT\":\"2017-03-25T12:00Z\"}]",
            }
        )
        {
            try
            {
                await GarminExtra.Read(
                    "activities",
                    "2017-03-25",
                    Database.Midnight(first, zone),
                    _ => Task.FromResult(JsonSerializer.Deserialize<JsonElement>(invalid))
                );
                throw new Exception(
                    "An incomplete or ambiguous activity page was accepted as full coverage."
                );
            }
            catch (SourceProblem) { }
        }
        if ((await api.GetAsync(path + "invalid")).StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("An unsupported training outcome must be rejected.");
        await sql.ExecuteAsync(
            """
            INSERT INTO source_windows(source_id,dataset,day,record_count)
                VALUES(@id,'activities','2017-04-05',0),(@id,'activities','2017-04-06',0);
            INSERT INTO sync_jobs(source_id,day,due_at,last_error)
                VALUES(@id,'2017-04-03',now()+interval '10 years',NULL),(@id,'2017-04-06',now()+interval '1 day','Fixture backoff');
            INSERT INTO excluded_days VALUES(@id,'2017-04-05');
            DELETE FROM migrations WHERE name LIKE '%.015.sql';
            """,
            parameters
        );
        await Database.Initialize(db);
        if (
            !await sql.ExecuteScalarAsync<bool>(
                """
                SELECT s.paused AND
                    EXISTS(SELECT FROM sync_jobs WHERE source_id=@id AND day='2017-04-03' AND due_at<=now()) AND
                    NOT EXISTS(SELECT FROM sync_jobs WHERE source_id=@id AND day='2017-04-05') AND
                    EXISTS(SELECT FROM sync_jobs WHERE source_id=@id AND day='2017-04-06' AND due_at>now() AND last_error IS NOT NULL)
                FROM sources s WHERE id=@id
                """,
                parameters
            )
        )
            throw new Exception(
                "Coverage upgrades must respect pauses, erasures and existing retry delays."
            );
        await sql.ExecuteAsync("DELETE FROM sources WHERE id=@id", new { id });
        Console.WriteLine(
            "OK training windows, FIT deduplication, load, next-night and next-day outcomes, missing coverage and corrections"
        );
    }
}
