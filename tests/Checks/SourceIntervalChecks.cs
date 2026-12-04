using System.Net;
using System.Net.Http.Json;
using Dapper;
using Life;
using Npgsql;

static class SourceIntervalChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql)
    {
        var id = Guid.NewGuid();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow, "Europe/Amsterdam"));
        var due = DateTime.UtcNow.Date.AddDays(2);
        var args = new { id, today, due };
        await sql.ExecuteAsync("""
            INSERT INTO sources(id,kind,label,base_url,secret,entity,interval_minutes,start_day,backfill_day,paused,next_run)
            VALUES(@id,'ha','Fixture schedule','','','sensor.fixture_interval',15,@today,@today,true,@due);
            INSERT INTO sync_jobs(source_id,day,due_at) VALUES(@id,@today,@due),(@id,@today::date-1,@due);
            INSERT INTO source_windows(source_id,dataset,day,record_count) VALUES(@id,'history',@today,0);
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,state,unit) VALUES
                (@id,'history','2012-10-28','environment','2012-10-28T00:02Z',18,null,'C'),
                (@id,'history','2012-10-28','environment','2012-10-28T00:04Z',22,null,'C'),
                (@id,'history','2012-10-28','environment','2012-10-28T00:05Z',26,null,'C'),
                (@id,'history','2012-10-28','environment','2012-10-28T01:02Z',null,'unavailable','C'),
                (@id,'history','2012-10-28','environment','2012-10-28T01:15Z',0,null,'C'),
                (@id,'statistics','2012-10-28','environment','2012-10-28T00:01Z',100,null,'C'),
                (@id,'history','2012-10-28','environment','2012-10-28T00:01Z',100,null,'F');
            """, args);
        async Task<HttpStatusCode> Set(int minutes, int expected)
        {
            using var reply = await api.PutAsJsonAsync($"connections/{id}/interval", new { minutes, expectedMinutes = expected });
            return reply.StatusCode;
        }
        if (await Set(5, 15) != HttpStatusCode.NoContent || await Set(5, 15) != HttpStatusCode.NoContent
            || await Set(20, 15) != HttpStatusCode.Conflict || await Set(0, 5) != HttpStatusCode.BadRequest
            || !await sql.ExecuteScalarAsync<bool>("""
                SELECT paused AND interval_minutes=5 AND next_run=@due
                    AND (SELECT due_at=@due-interval '10 minutes' FROM sync_jobs WHERE source_id=@id AND day=@today)
                    AND (SELECT due_at=@due FROM sync_jobs WHERE source_id=@id AND day=@today::date-1)
                FROM sources WHERE id=@id
                """, args))
            throw new Exception("Interval changes must reschedule today's successful window once and preserve other work.");
        await sql.ExecuteAsync("UPDATE sync_jobs SET last_error='fixture',due_at=@due WHERE source_id=@id AND day=@today", args);
        if (await Set(60, 5) != HttpStatusCode.NoContent ||
            !await sql.ExecuteScalarAsync<bool>("SELECT due_at=@due AND last_error='fixture' FROM sync_jobs WHERE source_id=@id AND day=@today", args))
            throw new Exception("Changing cadence must preserve a pending retry.");
        var path = $"series/{id}/bins?day=2012-10-28&metric=environment&unit=C&dataset=history&minutes=";
        var five = (await api.GetFromJsonAsync<SeriesTimeBin[]>(path + "5"))!;
        var quarter = (await api.GetFromJsonAsync<SeriesTimeBin[]>(path + "15"))!;
        if (five.Length != 4 || five[0].Mean != 20 || five[1].Mean != 26 || five[3].Mean != 0
            || quarter.Length != 3 || quarter[0].Mean != 22 || quarter[0].Minimum != 18 || quarter[0].Maximum != 26
            || quarter[0].Records != 3 || quarter[0].Numeric != 3 || quarter[1].Numeric != 0 || quarter[1].Records != 1
            || quarter[1].Mean != null || quarter[1].Start - quarter[0].Start != TimeSpan.FromHours(1)
            || (await api.GetAsync(path + "6")).StatusCode != HttpStatusCode.BadRequest)
            throw new Exception($"Unexpected intraday fixture bins: {string.Join(", ", five.AsEnumerable())}; {string.Join(", ", quarter.AsEnumerable())}");
        await sql.ExecuteAsync("""
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit) VALUES
              (@id,'history','2012-10-27','environment','2012-10-27T22:00Z',11,'C'),
              (@id,'history','2012-10-27','environment','2012-10-27T21:59:59Z',12,'C'),
              (@id,'history','2012-10-28','environment','2012-10-28T23:00Z',13,'C');
            """, args);
        var clockPath = path + "15&calendarDay=true";
        var clock = (await api.GetFromJsonAsync<SeriesTimeBin[]>(clockPath))!;
        if (clock.Length != 4 || clock[0].Mean != 11 || clock[0].Start != DateTimeOffset.Parse("2012-10-27T22:00Z")
            || !clock.Skip(1).SequenceEqual(quarter))
            throw new Exception("Clock bins must cover the platform day across reporting dates and both repeated hours.");
        await sql.ExecuteAsync("INSERT INTO excluded_days(source_id,day) VALUES(@id,'2012-10-28')", args);
        if ((await api.GetFromJsonAsync<SeriesTimeBin[]>(path + "5"))!.Length != 0)
            throw new Exception("Erased observation days cannot contribute to intraday summaries.");
        if ((await api.GetFromJsonAsync<SeriesTimeBin[]>(clockPath))!.Single().Mean != 11)
            throw new Exception("Clock bins must honor erasure by original source day.");
        Console.WriteLine("OK editable refresh cadence, retry protection and intraday observation bins");
    }
}
