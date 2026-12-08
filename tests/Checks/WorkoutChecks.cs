using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Life;
using Npgsql;

static class WorkoutChecks
{
    const string Range = "from=2024-03-30&to=2024-04-02";
    internal static readonly WorkoutReports.WorkoutTotals SampleTotals = new(1, 1, 1, 10125.5, 3600, 10125.5);
    internal static readonly WorkoutReports.WorkoutReport Sample = new("recorded-workouts-v1", "running",
        new(2024, 4, 1), new(2024, 4, 7), "Europe/Amsterdam", 7, 0, 0, SampleTotals,
        [new(new(2024, 4, 1), new(2024, 4, 7), 7, SampleTotals)],
        [new(new(2024, 4, 2), "running", 10125.5, 3600)]);

    internal static async Task Run(HttpClient http, NpgsqlConnection sql)
    {
        var id = Guid.NewGuid();
        var source = new SourceRow(id, "garmin-extra", "", "", "activities", 60, 0);
        var file = GarminFiles.SourceId;
        var day = new DateOnly(2024, 3, 31);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Amsterdam");
        var nearMidnight = new DateTime(2024, 3, 30, 23, 30, 0, DateTimeKind.Utc);
        await sql.ExecuteAsync("""
            INSERT INTO sources(id,kind,label,base_url,secret,entity,interval_minutes,start_day,backfill_day,paused)
            VALUES(@id,'garmin-extra','Fixture Garmin','','','activities',60,@day,@day,true)
            """, new { id, day });
        async Task Store(DateOnly date, object[] sessions)
        {
            var batch = GarminExtra.Parse("activities", JsonSerializer.SerializeToElement(sessions), Database.Midnight(date, zone));
            await using var tx = await sql.BeginTransactionAsync();
            await SyncWorker.Store(sql, tx, source, date, batch);
            await tx.CommitAsync();
        }
        object Activity(DateTime start, string? type, double? distance = 10125.5, double duration = 3600) => new
        {
            startTimeGMT = start,
            activityType = new { typeKey = type },
            activityName = "Fixture private activity name and address",
            distance,
            duration,
        };
        var original = new[] {
            Activity(nearMidnight, "treadmill_running"), Activity(nearMidnight.AddHours(8), "cycling"),
            Activity(nearMidnight.AddHours(9), "running"), Activity(nearMidnight.AddHours(10), null, null),
        };
        await Store(day, original);
        await Store(day, [Activity(nearMidnight, "cycling"), .. original.Skip(1)]);
        await Store(day, original);
        await Store(day.AddDays(1), [Activity(nearMidnight.AddHours(36), "trail_running", null, 1800)]);
        await Store(day.AddDays(2), [Activity(nearMidnight.AddHours(59), "running")]);
        await sql.ExecuteAsync("""
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,state,unit)
            SELECT @file,'fit-v1',day,metric,observed_at,value,state,unit FROM points
            WHERE source_id=@id AND observed_at IN (@at,@conflict)
              AND metric IN ('activity','activity.duration','activity.distance');
            UPDATE points SET state='Running' WHERE source_id=@file AND observed_at IN (@at,@conflict) AND metric='activity';
            UPDATE points SET value=1 WHERE source_id=@file AND observed_at=@conflict AND metric='activity.distance';
            INSERT INTO excluded_days(source_id,day) VALUES(@id,@erased);
            UPDATE source_windows SET received_at='2024-04-01T22:00:00Z' WHERE source_id=@id AND day=@day;
            UPDATE source_windows SET received_at='2024-04-01T20:00:00Z' WHERE source_id=@id AND day=@partial;
            """, new { file, id, day, at = nearMidnight, conflict = nearMidnight.AddHours(9),
                erased = day.AddDays(2), partial = day.AddDays(1) });
        using var report = await http.GetAsync("analyses/workouts?" + Range + "&sport=running");
        if (!report.IsSuccessStatusCode)
            throw new Exception($"Workout report failed with status {report.StatusCode}: {await report.Content.ReadAsStringAsync()}");
        var json = await report.Content.ReadFromJsonAsync<JsonElement>();
        var body = json.Deserialize<WorkoutReports.WorkoutReport>(Database.Json)!;
        if (body.Sessions.Length != 2 || body.Conflicts != 1 || body.UnknownSport != 1 || body.VerifiedDays != 1
            || body.Weeks.Length != 2 || body.Weeks[0].To != day || body.Weeks[1].From != day.AddDays(1)
            || body.Sessions[0] != new WorkoutReports.WorkoutSession(day, "running", 10125.5, 3600)
            || body.Sessions[1] != new WorkoutReports.WorkoutSession(day.AddDays(1), "running", null, 1800)
            || body.Totals != new WorkoutReports.WorkoutTotals(2, 1, 2, 10125.5, 5400, 10125.5)
            || json.GetRawText().Contains("Fixture"))
            throw new Exception("Workout reports must use the active sport, local date, deduplication, and safe session fields.");
        var cycling = await http.GetFromJsonAsync<WorkoutReports.WorkoutReport>("analyses/workouts?" + Range + "&sport=cycling");
        if (cycling?.Sessions.Single().Sport != "cycling")
            throw new Exception("Other sports must be independently selectable.");
        var csv = await http.GetStringAsync("analyses/workouts.csv?" + Range + "&sport=running");
        if (csv != "date,sport,distance_meters,duration_seconds\r\n2024-03-31,running,10125.5,3600\r\n2024-04-01,running,,1800\r\n")
            throw new Exception("The workout CSV must contain the same sessions in machine-readable units.");
        foreach (var query in new[] { Range + "&sport=not-a-sport", "from=2024-01-01&to=2025-01-02&sport=running" })
            if ((await http.GetAsync("analyses/workouts?" + query)).StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Workout reports must enforce supported sports and bounded periods.");
        using var anonymous = new HttpClient { BaseAddress = http.BaseAddress };
        if ((await anonymous.GetAsync("analyses/workouts?" + Range + "&sport=running")).StatusCode != HttpStatusCode.Unauthorized)
            throw new Exception("Workout reads must require an owner session.");

        const string tool = WorkoutReports.ToolName;
        var preview = new { tool, selection = "workouts", result = json };
        foreach (var change in new Action<JsonNode>[]
        {
            value => value["result"]!["sessions"]![0]!["route"] = new JsonArray(),
            value => value["result"]!["sessions"]![0]!["sport"] = "cycling",
            value => value["result"]!["totals"]!["count"] = 20,
            value => value["result"]!["weeks"]![0]!["verifiedDays"] = 10,
        })
        {
            var invalid = JsonSerializer.SerializeToNode(preview)!;
            change(invalid);
            if ((await http.PostAsJsonAsync("shares", new { tool, result = invalid })).StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("A workout grant must carry only coherent allowlisted report data.");
        }
        using var approved = await http.PostAsJsonAsync("shares", new { tool, result = preview });
        approved.EnsureSuccessStatusCode();
        var grant = (await approved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("grant").GetString();
        using var shared = await http.PostAsJsonAsync("shares/redeem", new { tool, grant });
        if (!shared.IsSuccessStatusCode || !JsonElement.DeepEquals(await shared.Content.ReadFromJsonAsync<JsonElement>(),
            JsonSerializer.SerializeToElement(preview))
            || (await http.PostAsJsonAsync("shares/redeem", new { tool, grant })).StatusCode != HttpStatusCode.NotFound)
            throw new Exception("A workout grant must return the exact report once.");
        await sql.ExecuteAsync("""
            DELETE FROM points WHERE source_id=@file AND dataset='fit-v1' AND observed_at IN (@at,@conflict);
            DELETE FROM sources WHERE id=@id;
            """, new { id, file, at = nearMidnight, conflict = nearMidnight.AddHours(9) });
        Console.WriteLine("OK workout sport selection, DST, deduplication, incomplete imports, erasure, CSV and one-time sharing");
    }
}
