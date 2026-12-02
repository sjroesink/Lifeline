using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Life;
using Npgsql;

static class SeriesHistoryChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql, Guid source)
    {
        await sql.ExecuteAsync("""
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,state,unit) VALUES
                (@source,'history','2018-10-28','fixture.history','2018-10-28T00:15Z',18,NULL,'°C'),
                (@source,'history','2018-10-28','fixture.history','2018-10-28T01:15Z',20,NULL,'°C'),
                (@source,'history','2018-10-28','fixture.history','2018-10-28T03:00Z',42,NULL,'°F'),
                (@source,'hourly','2018-10-28','fixture.history','2018-10-28T04:00Z',100,NULL,'°C'),
                (@source,'history','2018-10-29','fixture.history','2018-10-29T04:00Z',NULL,'unknown','°C'),
                (@source,'history','2018-10-29','fixture.history','2018-10-29T05:00Z',0,NULL,''),
                (@source,'history','2018-10-30','fixture.history','2018-10-30T00:00Z',25,NULL,'°C');
            INSERT INTO excluded_days VALUES(@source,'2018-10-30');
            """, new { source });
        var path = $"series/{source}/daily?dataset=history&metric=fixture.history&from=2018-10-27&to=2018-10-30";
        var rows = await api.GetFromJsonAsync<JsonElement>(path + "&unit=%C2%B0C");
        if (rows.GetArrayLength() != 4 || rows[0].Number("records") != 0
            || rows[0].Child("median").ValueKind != JsonValueKind.Null
            || rows[1].String("day") != "2018-10-28" || rows[1].Number("records") != 2
            || rows[1].Number("minimum") != 18 || rows[1].Number("median") != 19 || rows[1].Number("maximum") != 20
            || rows[2].Number("records") != 1 || rows[2].Number("numeric") != 0
            || rows[2].Child("median").ValueKind != JsonValueKind.Null || rows[3].Number("records") != 0)
            throw new Exception("Daily history must preserve both clock occurrences and isolate dataset, units, gaps and erasures.");
        if ((await api.GetFromJsonAsync<JsonElement>(path + "&unit="))[2].Number("median") != 0
            || (await api.GetAsync(path)).StatusCode != HttpStatusCode.BadRequest
            || (await api.GetAsync(path.Replace("2018-10-30", "2020-10-30") + "&unit=")).StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("Series history must support unitless zeroes and enforce the unit and range.");
        var catalog = await api.GetFromJsonAsync<JsonElement>("metrics?byDataset=true");
        if (catalog.EnumerateArray().Count(r => r.String("metric") == "fixture.history" && r.String("unit") == "°C") != 2)
            throw new Exception("Each resolution must be independently selectable.");
        await sql.ExecuteAsync("""
            DELETE FROM points WHERE source_id=@source AND metric='fixture.history';
            DELETE FROM excluded_days WHERE source_id=@source AND day='2018-10-30';
            """, new { source });
        Console.WriteLine("OK calendar series history, repeated clock hours, units, distinct resolutions, missing values and erasures");
    }
}
