using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Life;
using Npgsql;

static class SeriesPatternChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql, Guid garmin, Guid ha)
    {
        await sql.ExecuteAsync("""
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,state,unit) VALUES
                (@ha,'history','2024-10-06','fixture.pattern','2024-10-06T01:00Z',2,null,''),
                (@ha,'history','2024-10-13','fixture.pattern','2024-10-13T01:00Z',4,null,''),
                (@ha,'history','2024-10-20','fixture.pattern','2024-10-20T01:00Z',6,null,''),
                (@ha,'history','2024-10-20','fixture.pattern','2024-10-20T08:00Z',200,null,''),
                (@ha,'history','2024-10-27','fixture.pattern','2024-10-27T00:30Z',8,null,''),
                (@ha,'history','2024-10-27','fixture.pattern','2024-10-27T01:30Z',12,null,''),
                (@ha,'history','2024-11-10','fixture.pattern','2024-11-10T01:00Z',999,null,''),
                (@ha,'history','2024-11-17','fixture.pattern','2024-11-17T01:00Z',null,'unknown',''),
                (@ha,'history','2024-11-17','fixture.pattern','2024-11-17T02:00Z','Infinity',null,''),
                (@ha,'history','2024-11-17','fixture.pattern','2024-11-17T03:00Z','NaN',null,''),
                (@ha,'history','2024-11-17','fixture.pattern','2024-11-17T04:00Z',999,null,'another unit'),
                (@ha,'hourly','2024-11-17','fixture.pattern','2024-11-17T01:00Z',999,null,''),
                (@garmin,'daily','2024-11-17','fixture.pattern','2024-11-17T01:00Z',50,null,'');
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT @ha,'history','2024-11-03','fixture.pattern',timestamptz '2024-11-03T01:00Z'+i*interval '1 minute',14,''
            FROM generate_series(0,59) i;
            INSERT INTO excluded_days(source_id,day) VALUES(@ha,'2024-11-10');
            """, new { ha, garmin });
        const string period = "from=2024-10-06&to=2024-11-17&metric=fixture.pattern";
        var path = $"series/{ha}/patterns?dataset=history&{period}";
        var result = (await api.GetFromJsonAsync<SeriesPatternReport>(path + "&unit="))!;
        SeriesPatternCell Sunday(int band) => result.Cells.Single(cell => cell.Weekday == 7 && cell.Band == band);
        if (result.Method != "series-calendar-median-v1" || result.Zone != "Europe/Amsterdam" || result.MinimumDays != 5
            || result.Cells.Length != 35 || Sunday(-1) != new SeriesPatternCell(7, -1, 7, 5, 1, 4, 10, 14)
            || Sunday(0) != new SeriesPatternCell(7, 0, 7, 5, 1, 4, 6, 10)
            || Sunday(1) != new SeriesPatternCell(7, 1, 7, 1, 1, null, null, null)
            || result.Cells.Single(cell => cell.Weekday == 1 && cell.Band == -1) != new SeriesPatternCell(1, -1, 6, 0, 0, null, null, null))
            throw new Exception("Pattern reports must pair equal-weight day medians, local clock bands, sparse readings and erased days correctly.");
        const string tool = "summarize_patterns";
        var preview = new { tool, selection = "series-pattern", result = new
        {
            result.Method, result.Zone, result.MinimumDays, source = "Fixture sensor", dataset = "history", metric = "fixture.pattern",
            unit = "", from = "2024-10-06", to = "2024-11-17", band = 0, cells = result.Cells.Where(cell => cell.Band == 0).ToArray(),
        } };
        using (var issued = await api.PostAsJsonAsync("shares", new { tool, result = preview }))
        {
            issued.EnsureSuccessStatusCode();
            var grant = (await issued.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("grant").GetString();
            using var redeemed = await api.PostAsJsonAsync("shares/redeem", new { tool, grant });
            if (!JsonElement.DeepEquals(await redeemed.Content.ReadFromJsonAsync<JsonElement>(), JsonSerializer.SerializeToElement(preview, Database.Json)))
                throw new Exception("The reviewed pattern must be delivered exactly as approved.");
        }
        var malformed = JsonSerializer.SerializeToNode(preview, Database.Json)!;
        malformed["result"]!["cells"]![0]!["observedAt"] = "2024-10-06T01:00Z";
        using (var response = await api.PostAsJsonAsync("shares", new { tool, result = malformed }))
            if (response.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("A pattern grant may not carry individual observation details.");
        malformed["result"]!["cells"]![0]!.AsObject().Remove("observedAt");
        malformed["result"]!["cells"]![0]!["median"] = 42;
        using (var response = await api.PostAsJsonAsync("shares", new { tool, result = malformed }))
            if (response.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Sparse weekday rows must keep their statistics suppressed in pattern grants.");
        var daily = (await api.GetFromJsonAsync<SeriesPatternReport>($"series/{garmin}/patterns?dataset=daily&{period}&unit="))!;
        if (daily.Cells.Length != 7 || daily.Cells.Any(cell => cell.Band != -1) || daily.Cells.Single(cell => cell.Weekday == 7).Reported != 1)
            throw new Exception("Date-only datasets must retain coverage without implying a clock time.");
        foreach (var (kind, dataset, unit) in new[] { ("weather", "weather-era5", "°C"), ("air", "air-hourly", "µg/m³") })
        {
            var source = Guid.NewGuid();
            await sql.ExecuteAsync("""
                INSERT INTO sources(id,kind,label,base_url,secret,entity,interval_minutes,start_day,paused,backfill_day)
                VALUES(@source,@kind,'Fixture','','','0.0,0.0',60,'2024-10-06',true,'2024-10-06');
                INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
                VALUES(@source,@dataset,'2024-10-06','fixture.pattern','2024-10-06T14:00Z',42,@unit);
                """, new { source, kind, dataset, unit });
            var timed = (await api.GetFromJsonAsync<SeriesPatternReport>($"series/{source}/patterns?dataset={dataset}&{period}&unit={Uri.EscapeDataString(unit)}"))!;
            if (timed.Cells.Length != 35 || timed.Cells.Single(cell => cell.Band == 2 && cell.Weekday == 7).Reported != 1)
                throw new Exception("Both weather and air quality must use their local observation clocks.");
        }
        foreach (var invalid in new[] { path, path + "&unit=&unit=", $"series/{ha}/patterns?dataset=history&from=2024-01-01&to=2025-01-01&metric=fixture.pattern&unit=" })
        {
            using var response = await api.GetAsync(invalid);
            if (response.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Pattern reports must reject ambiguous units and oversized periods.");
        }
        Console.WriteLine("OK recurring series patterns, equal day weighting, repeated clocks, sparse coverage and erased days");
    }
}
