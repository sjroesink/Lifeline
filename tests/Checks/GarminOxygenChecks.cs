using System.Text.Json;
using Dapper;
using Life;
using Npgsql;

static class GarminOxygenChecks
{
    internal static async Task Run(NpgsqlConnection sql, NpgsqlDataSource db)
    {
        var date = new DateOnly(2024, 10, 27);
        var midnight = Database.Midnight(date, TimeZoneInfo.FindSystemTimeZoneById("Europe/Amsterdam"));
        var observed = new DateTime(2024, 10, 27, 1, 0, 0, DateTimeKind.Utc);
        const string payload = """
            {
                "avgSleepSpO2":96,
                "spO2SingleValuesDescriptorList":[
                    {"spo2ValueDescriptorIndex":1,"spo2ValueDescriptorKey":"timestamp"},
                    {"spo2ValueDescriptorIndex":0,"spo2ValueDescriptorKey":"spo2Reading"}],
                "spO2SingleValues":[[98,1729990800000],[null,1729990860000],[0,1729990900000]],
                "spO2HourlyAveragesDescriptorList":[
                    {"spo2ValueDescIndex":0,"spo2ValueDescKey":"timestamp"},
                    {"spo2ValueDescIndex":2,"spo2ValueDescKey":"spo2Level"},
                    {"spo2ValueDescIndex":1,"spo2ValueDescKey":"monitoringEnvironmentLevel"}],
                "spO2HourlyAverages":[[1729990800000,3,95],[1729994400000,1,-1]]
            }
            """;
        var batch = await GarminExtra.Read("spo2", "2024-10-27", midnight, path =>
            path == "/wellness-service/wellness/daily/spo2acclimation/2024-10-27"
                ? Task.FromResult(JsonSerializer.Deserialize<JsonElement>(payload))
                : throw new Exception("Unexpected Garmin oxygen route.")
        );
        Point[] expected = [
            new("spo2.sleep", midnight, 96, null, "%"),
            new("spo2", observed, 98, null, "%"),
            new("spo2.hourly", observed, 95, null, "%"),
        ];
        if (!batch.Points.SequenceEqual(expected))
            throw new Exception("Oxygen readings must retain their timestamp, unit and resolution.");
        Batch Parse(string json) =>
            GarminExtra.Parse("spo2", JsonSerializer.Deserialize<JsonElement>(json), midnight);
        if (Parse("""{"spO2SingleValues":null,"spO2HourlyAverages":[]}""").Points.Count != 0)
            throw new Exception("An empty oxygen report must remain a gap.");
        var legacy = Parse("""
            {"spO2SingleValuesDescriptorList":[{"spo2ValueDescIndex":0,"spo2ValueDescKey":"timestamp"},
                {"spo2ValueDescIndex":1,"spo2ValueDescKey":"spo2Level"}],
             "spO2SingleValues":[[1729990800000,98]]}
            """);
        if (legacy.Points.Single() != expected[1])
            throw new Exception("Previously supported individual measurements must remain readable.");
        try
        {
            Parse(payload.Replace("spo2Reading", "unknownColumn"));
            throw new Exception("Unrecognized columns with populated rows must be reported.");
        }
        catch (SourceProblem) { }

        var id = Guid.NewGuid();
        await sql.ExecuteAsync(
            """
            INSERT INTO sources(id,kind,label,base_url,secret,entity,interval_minutes,start_day,backfill_day,paused)
                VALUES(@id,'garmin-extra','Oxygen fixture','','','spo2',60,@date,@date,true);
            INSERT INTO raw_records(source_id,dataset,day,hash,payload)
                SELECT @id,'spo2',@date::date+i,'fixture',CASE WHEN i=3 THEN '{"spO2SingleValues":[]}'::jsonb
                    ELSE @payload::jsonb END FROM generate_series(0,3) i;
            INSERT INTO sync_jobs(source_id,day,last_error,due_at)
                VALUES(@id,@date,NULL,now()+interval '10 years'),(@id,@date::date+1,'Backoff fixture',now()+interval '1 day');
            INSERT INTO excluded_days VALUES(@id,@date::date+2);
            DELETE FROM migrations WHERE name LIKE '%.017.sql';
            """,
            new { id, date, payload }
        );
        await Database.Initialize(db);
        if (!await sql.ExecuteScalarAsync<bool>(
            """
            SELECT s.paused AND
                EXISTS(SELECT FROM sync_jobs WHERE source_id=@id AND day=@date AND due_at<=now()) AND
                EXISTS(SELECT FROM sync_jobs WHERE source_id=@id AND day=@date::date+1 AND due_at>now() AND last_error IS NOT NULL) AND
                NOT EXISTS(SELECT FROM sync_jobs WHERE source_id=@id AND day>=@date::date+2)
            FROM sources s WHERE id=@id
            """, new { id, date }))
            throw new Exception("Rechecking historical oxygen data must respect exclusions, empty lists and backoff.");
        var source = new SourceRow(id, "garmin-extra", "", "", "spo2", 60, 0);
        await using var tx = await sql.BeginTransactionAsync();
        await SyncWorker.Store(sql, tx, source, date, batch);
        await SyncWorker.Store(sql, tx, source, date, batch);
        if (await sql.ExecuteScalarAsync<int>("SELECT count(*) FROM points WHERE source_id=@id", new { id }, tx) != expected.Length)
            throw new Exception("Reimport must preserve distinct oxygen series without duplicate points.");
        await tx.CommitAsync();
        await sql.ExecuteAsync("DELETE FROM sources WHERE id=@id", new { id });
    }
}
