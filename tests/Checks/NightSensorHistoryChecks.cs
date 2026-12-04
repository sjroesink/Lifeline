using System.Net;
using System.Net.Http.Json;
using Dapper;
using Life;
using Npgsql;

static class NightSensorHistoryChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql, Guid watch, Guid sensor)
    {
        var args = new { watch, sensor };
        await sql.ExecuteAsync("""
            INSERT INTO nights(source_id,day,start_at,end_at,seconds)
            VALUES(@watch,'2017-10-29','2017-10-28T21:50Z','2017-10-29T02:45Z',17000);
            INSERT INTO source_windows(source_id,dataset,day,received_at,record_count)
            VALUES(@sensor,'history','2017-10-29','2017-10-29T02:30Z',4);
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,state,unit) VALUES
                (@sensor,'history','2017-10-29','environment','2017-10-29T00:00Z',18,null,'°C'),
                (@sensor,'history','2017-10-29','environment','2017-10-29T00:25Z',null,'unavailable','°C'),
                (@sensor,'history','2017-10-29','environment','2017-10-29T01:25Z',0,null,'°C'),
                (@sensor,'history','2017-10-29','environment','2017-10-29T02:00Z',null,'eco',''),
                (@sensor,'hourly','2017-10-28','environment.hour.mean','2017-10-28T21:00Z',17,null,'°C'),
                (@sensor,'hourly','2017-10-29','environment.hour.mean','2017-10-29T00:00Z',18,null,'°C'),
                (@sensor,'hourly','2017-10-29','environment.hour.mean','2017-10-29T01:00Z',19,null,'°C');
            """, args);
        var path = $"days/2017-10-29/environment?nightSource={watch}&sensor={sensor}";
        async Task<NightSensorHistory.NightSensorPage> Read(string suffix = "") =>
            (await api.GetFromJsonAsync<NightSensorHistory.NightSensorPage>(path + suffix))!;
        var page = await Read();
        var detail = page.Intervals.Where(i => i.Kind != "hourly").ToArray();
        var hours = page.Intervals.Where(i => i.Kind == "hourly").ToArray();
        if (!detail.Select(i => i.Kind).SequenceEqual(["gap","numeric","unavailable","numeric","state","gap"])
            || detail[1].Value != 18 || detail[3].Value != 0 || detail[4].State != "eco"
            || detail[2].Ends-detail[2].Starts != TimeSpan.FromHours(1)
            || detail[0].Ends-detail[0].Starts != TimeSpan.FromMinutes(130)
            || detail[5].Ends-detail[5].Starts != TimeSpan.FromMinutes(15)
            || hours.Length != 3 || hours[0].Starts >= detail[0].Starts
            || hours.Any(i => i.Ends-i.Starts != TimeSpan.FromHours(1)) || page.NextOffset != null)
            throw new Exception("Night history must distinguish missing detail, reported outages, retained states and complete Recorder hours.");
        await sql.ExecuteAsync("""
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT @sensor,'history','2017-10-29','environment',timestamptz '2017-10-29T00:00Z'+i*interval '1 second',18,'°C'
            FROM generate_series(1,111)i;
            """, args);
        var first = await Read();
        var second = await Read("&offset=" + first.NextOffset);
        if (first.Intervals.Length != 100 || first.NextOffset != 100 || second.NextOffset != null
            || first.Intervals.Concat(second.Intervals).Distinct().Count() != 120)
            throw new Exception("Dense night histories must page through every retained interval.");
        await sql.ExecuteAsync("INSERT INTO excluded_days VALUES(@sensor,'2017-10-29')", args);
        var erased = await Read();
        if (erased.Intervals.Length != 2 || erased.Intervals.Count(i => i.Kind == "gap") != 1
            || (await api.GetAsync(path + "&offset=-1")).StatusCode != HttpStatusCode.BadRequest
            || (await api.GetAsync(path.Replace(watch.ToString(), Guid.NewGuid().ToString()))).StatusCode != HttpStatusCode.NotFound)
            throw new Exception("Erased sensor days and unselected nights must not expose measurements.");
        await sql.ExecuteAsync("INSERT INTO excluded_days VALUES(@watch,'2017-10-29')", args);
        if ((await api.GetAsync(path)).StatusCode != HttpStatusCode.NotFound)
            throw new Exception("An excluded night must not expose its sleep window.");
        Console.WriteLine("OK night sensor detail, Recorder hours, outages, DST, pagination and erasure");
    }
}
