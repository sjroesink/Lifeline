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
        await CheckCalendar(api, sql, ha);
    }

    static async Task CheckCalendar(HttpClient api, NpgsqlConnection sql, Guid ha)
    {
        await sql.ExecuteAsync("""
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            VALUES(@ha,'history','2025-01-01','fixture.pattern','2024-12-31T23:15Z',16,'');
            """, new { ha });
        var path = $"series/{ha}/calendar?dataset=history&metric=fixture.pattern&unit=";
        var monthly = (await api.GetFromJsonAsync<SeriesCalendarBucket[]>(path + "&from=2024-10-06&to=2025-01-01&groupBy=month"))!;
        SeriesCalendarBucket Bucket(string period, string from, string to, int fullDays, long days,
            long reported, long excluded, double? min, double? median, double? max) =>
            new(DateOnly.Parse(period), DateOnly.Parse(from), DateOnly.Parse(to), fullDays, days, reported, excluded, min, median, max);
        if (!monthly.SequenceEqual(new[] {
            Bucket("2024-10-01", "2024-10-06", "2024-10-31", 31, 26, 4, 0, 2, 7, 103),
            Bucket("2024-11-01", "2024-11-01", "2024-11-30", 30, 30, 1, 1, 14, 14, 14),
            Bucket("2024-12-01", "2024-12-01", "2024-12-31", 31, 31, 0, 0, null, null, null),
            Bucket("2025-01-01", "2025-01-01", "2025-01-01", 31, 1, 1, 0, 16, 16, 16),
        }))
            throw new Exception("Calendar months must retain partial boundaries, empty and erased days, and one vote per source day.");
        var weekly = (await api.GetFromJsonAsync<SeriesCalendarBucket[]>(path + "&from=2024-12-29&to=2025-01-01&groupBy=week"))!;
        if (!weekly.SequenceEqual(new[] {
            Bucket("2024-12-23", "2024-12-29", "2024-12-29", 7, 1, 0, 0, null, null, null),
            Bucket("2024-12-30", "2024-12-30", "2025-01-01", 7, 3, 1, 0, 16, 16, 16),
        }))
            throw new Exception("ISO weeks must start on Monday and span the calendar year boundary.");
        var yearly = (await api.GetFromJsonAsync<SeriesCalendarBucket[]>(path + "&from=2021-01-01&to=2025-01-01&groupBy=year"))!;
        if (yearly.Length != 5 || yearly[0].Median != null || yearly[3] !=
            Bucket("2024-01-01", "2024-01-01", "2024-12-31", 366, 366, 5, 1, 2, 10, 103)
            || yearly[4] != Bucket("2025-01-01", "2025-01-01", "2025-01-01", 365, 1, 1, 0, 16, 16, 16))
            throw new Exception("Calendar years must retain multi-year coverage and handle leap days.");
        await CheckCalendarShare(api, yearly);
        const string dates = "&from=2024-01-01&to=2025-01-01";
        foreach (var invalid in new[] {
            path + dates + "&groupBy=day",
            path.Replace("&unit=", "", StringComparison.Ordinal) + dates + "&groupBy=year",
            path + dates + "&groupBy=year&unit=",
            path + "&from=2000-01-01&to=2025-01-01&groupBy=year",
            path + "&from=2025-01-01&to=2024-01-01&groupBy=year",
        })
        {
            using var response = await api.GetAsync(invalid);
            if (response.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Calendar trends must reject ambiguous units, reversed or oversized periods, and unsupported grouping.");
        }
        Console.WriteLine("OK calendar trends across weeks, months, years, sparse data and excluded source days");
    }

    static async Task CheckCalendarShare(HttpClient api, SeriesCalendarBucket[] years)
    {
        const string tool = CalendarShare.ToolName;
        var preview = new { tool, selection = "series-calendar", result = new
        {
            method = CalendarShare.Method, source = "Fixture", dataset = "history", metric = "fixture.pattern", unit = "",
            from = "2021-01-01", to = "2025-01-01", groupBy = "year", minimumDays = CalendarShare.MinimumDays,
            buckets = years.Select(row => new { row.From, row.To, row.Possible, row.Reported, row.Excluded,
                median = row.Reported < CalendarShare.MinimumDays ? null : row.Median }).ToArray(),
        } };
        var issued = await api.PostAsJsonAsync("shares", new { tool, result = preview });
        issued.EnsureSuccessStatusCode();
        var grant = (await issued.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("grant").GetString();
        using var delivered = await api.PostAsJsonAsync("shares/redeem", new { tool, grant });
        if (!JsonElement.DeepEquals(await delivered.Content.ReadFromJsonAsync<JsonElement>(),
            JsonSerializer.SerializeToElement(preview, Database.Json)))
            throw new Exception("The approved calendar aggregates must be released without changing their values or metadata.");
        Action<JsonNode>[] invalid = [
            json => json["result"]!["sourceId"] = Guid.NewGuid().ToString(),
            json => json["result"]!["buckets"]![0]!["observations"] = new JsonArray(14),
            json => json["result"]!["buckets"]![4]!["median"] = 16,
            json => json["result"]!["buckets"]![3]!["median"] = null,
            json => json["result"]!["buckets"]![3]!["excluded"] = 366,
            json => json["result"]!["buckets"]![3]!["from"] = "2024-01-02",
            json => json["result"]!["buckets"]!.AsArray().RemoveAt(0),
        ];
        foreach (var mutate in invalid)
        {
            var json = JsonSerializer.SerializeToNode(preview, Database.Json)!;
            mutate(json);
            using var refused = await api.PostAsJsonAsync("shares", new { tool, result = json });
            if (refused.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("The calendar policy must enforce metadata, exact calendar coverage and suppression of sparse results.");
        }
        Console.WriteLine("OK calendar grant contains only approved aggregate coverage and medians from at least five reporting days");
    }
}
