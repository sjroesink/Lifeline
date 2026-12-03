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
        await CheckPages(api, sql, source);
        await sql.ExecuteAsync("""
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,state,unit) VALUES
                (@source,'history','2018-10-20','fixture.history','2018-10-20T08:00Z',100,NULL,'°C'),
                (@source,'history','2018-10-21','fixture.history','2018-10-21T08:00Z',0,NULL,'°C'),
                (@source,'history','2018-10-22','fixture.history','2018-10-22T08:00Z',6,NULL,'°C'),
                (@source,'history','2018-10-22','fixture.history','2018-10-22T09:00Z',10,NULL,'°C'),
                (@source,'history','2018-10-22','fixture.history','2018-10-22T10:00Z',14,NULL,'°C'),
                (@source,'history','2018-10-26','fixture.history','2018-10-26T08:00Z',20,NULL,'°C'),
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
        var singleDay = path.Replace("from=2018-10-27&to=2018-10-30", "from=2018-10-26&to=2018-10-26");
        var first = (await api.GetFromJsonAsync<SeriesDaySummary[]>(singleDay + "&unit=%C2%B0C"))!.Single();
        var unitless = (await api.GetFromJsonAsync<SeriesDaySummary[]>(path + "&unit="))!;
        if (first.RollingDays != 4 || first.RollingMean != 32.5
            || rows[0].Number("rollingDays") != 3 || rows[0].Child("rollingMean").ValueKind != JsonValueKind.Null
            || rows[1].Number("rollingDays") != 3 || Math.Abs(rows[1].GetProperty("rollingMean").GetDouble() - 49d/3) > 1e-10
            || rows[2].Number("rollingDays") != 2 || rows[2].Child("rollingMean").ValueKind != JsonValueKind.Null
            || rows[3].Number("rollingDays") != 2 || rows[3].Child("rollingMean").ValueKind != JsonValueKind.Null
            || unitless[0].RollingDays != 0 || unitless[2].RollingDays != 1 || unitless[2].RollingMean != 0)
            throw new Exception("Weekly trends must weight each retained day's median once across the reporting boundary and leave unmeasured days blank.");
        if (unitless[2].Median != 0
            || (await api.GetAsync(path)).StatusCode != HttpStatusCode.BadRequest
            || (await api.GetAsync(path.Replace("2018-10-30", "2020-10-30") + "&unit=")).StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("Series history must support unitless zeroes and enforce the unit and range.");
        var catalog = await api.GetFromJsonAsync<JsonElement>("series");
        if (catalog.GetRawText() != (await api.GetFromJsonAsync<JsonElement>("metrics?byDataset=true")).GetRawText())
            throw new Exception("The explicit series catalog must match the existing dataset-specific catalog.");
        if (catalog.EnumerateArray().Count(r => r.String("metric") == "fixture.history" && r.String("unit") == "°C") != 2)
            throw new Exception("Each resolution must be independently selectable.");
        await sql.ExecuteAsync("""
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit) VALUES
                (@source,'history','2018-10-27','fixture.history','2018-10-27T18:00Z',18,'°C');
            """, new { source });
        var summaryPath = path.Replace("/daily?", "/summary?");
        var summary = (await api.GetFromJsonAsync<SeriesPeriodSummary>(summaryPath + "&unit=%C2%B0C"))!;
        if (summary.Records != 4 || summary.Numeric != 3 || summary.DaysWithRecords != 3 || summary.DaysWithNumbers != 2
            || summary.Median != 18 || summary.Minimum != 18 || summary.Maximum != 20
            || summary.Mean is not double mean || Math.Abs(mean - 56.0 / 3) > 1e-8
            || summary.MinimumAt != new DateTime(2018, 10, 27, 18, 0, 0, DateTimeKind.Utc)
            || summary.MaximumAt != new DateTime(2018, 10, 28, 1, 15, 0, DateTimeKind.Utc)
            || summary.LatestState != "unknown" || summary.LatestValue != null
            || summary.LatestAt != new DateTime(2018, 10, 29, 4, 0, 0, DateTimeKind.Utc))
            throw new Exception("A period summary must aggregate individual readings and retain the actual latest state.");
        var empty = (await api.GetFromJsonAsync<SeriesPeriodSummary>(summaryPath + "&unit=not-present"))!;
        var zero = (await api.GetFromJsonAsync<SeriesPeriodSummary>(summaryPath + "&unit="))!;
        if (empty.Records != 0 || empty.Mean != null || empty.LatestAt != null || zero.Mean != 0
            || (await api.GetAsync(summaryPath)).StatusCode != HttpStatusCode.BadRequest
            || (await api.GetAsync(summaryPath.Replace("2018-10-30", "2020-10-30") + "&unit=")).StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("Period questions must preserve empty series and true zeroes and enforce their bounds.");
        var repeatHour = (await api.GetFromJsonAsync<SeriesPeriodSummary>(summaryPath + "&unit=%C2%B0C&fromClock=02:15&untilClock=03:00"))!;
        var after = (await api.GetFromJsonAsync<SeriesPeriodSummary>(summaryPath + "&unit=%C2%B0C&fromClock=02:15&strictStart=true"))!;
        var overnight = (await api.GetFromJsonAsync<SeriesPeriodSummary>(summaryPath + "&unit=%C2%B0C&fromClock=20:00&untilClock=05:00"))!;
        if (repeatHour.Records != 2 || repeatHour.Mean != 19 || after.Numeric != 1 || after.Mean != 18
            || overnight.Records != 3 || overnight.Numeric != 3
            || (await api.GetAsync(summaryPath + "&unit=&fromClock=25:30")).StatusCode != HttpStatusCode.BadRequest
            || (await api.GetAsync(summaryPath + "&unit=&fromClock=08:00&untilClock=08:00")).StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("Clock windows must honor both repeated hours, midnight wrapping and the exact boundary.");
        await sql.ExecuteAsync("""
            DELETE FROM points WHERE source_id=@source AND metric='fixture.history';
            DELETE FROM excluded_days WHERE source_id=@source AND day='2018-10-30';
            """, new { source });
        Console.WriteLine("OK calendar series history, repeated clock hours, units, distinct resolutions, missing values and erasures");
    }

    static async Task CheckPages(HttpClient api, NpgsqlConnection sql, Guid source)
    {
        await sql.ExecuteAsync("""
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT @source,dataset,'2018-10-28','fixture.dense',
                timestamptz '2018-10-28T01:15Z' + i * interval '1 microsecond',
                i*2+offset_value,'' FROM generate_series(0,5000) i
                CROSS JOIN (VALUES('a',0),('b',1)) v(dataset,offset_value)
            """, new { source });
        var path = $"series/{source}/points?metric=fixture.dense&day=2018-10-28&unit=";
        var legacy = await api.GetFromJsonAsync<JsonElement>(path);
        if (legacy.GetArrayLength() != 10000 || legacy[0].TryGetProperty("dataset", out _))
            throw new Exception("Unpaged point requests must retain their original array contract.");
        var expected = 0;
        string? cursor = null;
        do
        {
            var page = await api.GetFromJsonAsync<JsonElement>(path + "&pageSize=999" +
                (cursor == null ? "" : "&cursor=" + cursor));
            var points = page.GetProperty("points");
            if (points.GetArrayLength() is 0 or > 999)
                throw new Exception("The server must enforce the page size.");
            foreach (var point in points.EnumerateArray())
                if (point.Number("value") != expected++)
                    throw new Exception("Keyset pages must retain every dataset at the same instant, in order.");
            cursor = page.String("nextCursor");
            if (expected == 999)
            {
                if (cursor == null || (await api.GetAsync(path + "&dataset=a&cursor=" + cursor)).StatusCode != HttpStatusCode.BadRequest)
                    throw new Exception("A cursor must remain bound to its original selection.");
                await sql.ExecuteAsync("""
                    INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
                    VALUES(@source,'a','2018-10-28','fixture.dense','2018-10-28T01:14Z',-1,'')
                    """, new { source });
            }
        } while (cursor != null && expected <= 10002);
        if (expected != 10002 || cursor != null)
            throw new Exception("The final short page must end the sequence beyond 10,000 readings.");
        foreach (var invalid in new[] { "pageSize=0", "pageSize=1001", "cursor=%%%", "cursor=bnVsbA" })
            if ((await api.GetAsync(path + "&" + invalid)).StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Malformed cursors and unsupported page sizes must be rejected.");
        await sql.ExecuteAsync("DELETE FROM points WHERE source_id=@source AND metric='fixture.dense'", new { source });
        Console.WriteLine("OK precise, bounded series pagination beyond 10,000 readings across overlapping datasets");
    }
}
