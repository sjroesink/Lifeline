using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Npgsql;

static class HomeCoverageChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql, Guid id, Guid other)
    {
        await sql.ExecuteAsync(
            """
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,state,unit) VALUES
                (@id,'history','2010-10-31','environment','2010-10-30T21:59Z',999,null,'K'),
                (@id,'history','2010-10-31','environment','2010-10-31T23:00Z',999,null,'K'),
                (@id,'history','2010-10-31','environment','2010-10-30T22:00Z',0,'0','°C'),
                (@id,'history','2010-10-31','environment','2010-10-31T22:59Z',null,'open',''),
                (@id,'history','2010-10-31','environment','2010-10-31T20:00Z',null,'unknown',''),
                (@id,'hourly','2010-10-31','environment.hour.mean','2010-10-31T00:00Z',11,null,'°C'),
                (@id,'hourly','2010-10-31','environment.hour.mean','2010-10-31T01:00Z',12,null,'°C'),
                (@id,'hourly','2010-10-31','environment.hour.mean','2010-10-31T02:00Z',55,null,'°F'),
                (@id,'history','2010-10-30','environment','2010-10-30T02:00Z',null,'closed',''),
                (@id,'history','2010-10-29','environment','2010-10-29T02:00Z',null,'erased',''),
                (@other,'history','2010-10-31','environment','2010-10-31T22:00Z',null,'private fixture','');
            INSERT INTO excluded_days VALUES(@id,'2010-10-29');
            INSERT INTO source_windows(source_id,dataset,day,record_count,received_at) VALUES
                (@id,'history','2010-10-31',0,'2010-12-01T10:00Z'),
                (@id,'hourly-unsupported','2010-10-31',0,'2010-12-01T10:00Z'),
                (@id,'hourly','2010-10-31',3,'2010-12-02T10:00Z'),
                (@id,'history','2010-10-29',1,'2010-12-02T10:00Z');
            INSERT INTO sync_jobs(source_id,day,last_error) VALUES(@id,'2010-10-29','private fixture'),(@id,'2010-10-30','private fixture');
            """,
            new { id, other }
        );
        var path = $"connections/{id}/coverage/home-assistant?day=";
        var day = await api.GetFromJsonAsync<JsonElement>(path + "2010-10-31");
        var readings = day.GetProperty("readings").EnumerateArray().ToDictionary(
            r => (r.GetProperty("kind").GetString()!, r.GetProperty("unit").GetString()!)
        );
        var celsiusHours = readings[("environment.hour.mean", "°C")];
        if (
            readings.Count != 5
            || celsiusHours.GetProperty("samples").GetInt32() != 2
            || celsiusHours.GetProperty("value").GetDouble() != 12
            || readings[("environment.hour.mean","°F")].GetProperty("value").GetDouble() != 55
            || readings[("numeric","°C")].GetProperty("value").GetDouble() != 0
            || readings[("state","")].GetProperty("state").GetString() != "open"
            || readings[("unavailable","")].GetProperty("samples").GetInt32() != 1
            || day.GetProperty("history").GetProperty("records").GetInt32() != 0
            || day.GetProperty("recorder").GetProperty("dataset").GetString() != "hourly"
            || day.GetRawText().Contains("private fixture")
        )
            throw new Exception("Sensor checks must distinguish stored detail, missing states, units and latest import receipts across the repeated hour.");
        var live = await api.GetFromJsonAsync<JsonElement>(path + "2010-10-30");
        var erased = await api.GetFromJsonAsync<JsonElement>(path + "2010-10-29");
        if (
            live.GetProperty("history").ValueKind != JsonValueKind.Null
            || !live.GetProperty("retryFailed").GetBoolean()
            || live.GetProperty("readings").GetArrayLength() != 1
            || !erased.GetProperty("excluded").GetBoolean()
            || erased.GetProperty("retryFailed").GetBoolean()
            || erased.GetProperty("readings").GetArrayLength() != 0
            || erased.GetProperty("history").ValueKind != JsonValueKind.Null
            || (await api.GetAsync($"connections/{other}/coverage/home-assistant?day=2010-10-29")).StatusCode != HttpStatusCode.NotFound
        )
            throw new Exception("Sensor verification must respect source identity, erasure and live-only observations.");
        Console.WriteLine("OK owner sensor checks separate stored states and hourly readings from the latest retention evidence");
    }
}
