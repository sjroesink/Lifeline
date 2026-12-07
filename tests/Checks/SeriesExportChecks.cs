using System.Net;
using System.Text;
using Dapper;
using Microsoft.VisualBasic.FileIO;
using Npgsql;

static class SeriesExportChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql)
    {
        var source = Guid.NewGuid();
        var other = Guid.NewGuid();
        await sql.ExecuteAsync("""
            INSERT INTO sources(id,kind,label,base_url,secret,entity,interval_minutes,start_day,paused,backfill_day)
            VALUES(@source,'ha','+Fixture, "temperature"','','','sensor.fixture',5,'2024-10-25',true,'2024-10-25'),
                (@other,'ha','Fixture other','','','sensor.other',5,'2024-10-25',true,'2024-10-25');
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,state,unit) VALUES
                (@source,'history','2024-10-25','fixture.export','2024-10-25T01:00Z',111,null,'°C'),
                (@source,'history','2024-10-26','fixture.export','2024-10-26T01:00Z',222,null,'°C'),
                (@source,'history','2024-10-27','fixture.export','2024-10-26T22:15Z',null,E'Café, "open"\r\nNext line','°C'),
                (@source,'history','2024-10-27','fixture.export','2024-10-27T00:30Z',-12.5,null,'°C'),
                (@source,'history','2024-10-27','fixture.export','2024-10-27T01:30Z',null,'=Fixture','°C'),
                (@source,'history','2024-10-27','fixture.export','2024-10-27T03:00Z','Infinity',null,'°C'),
                (@source,'history','2024-10-27','fixture.export','2024-10-27T03:05Z',null,null,'°C'),
                (@source,'history','2024-10-27','fixture.export','2024-10-27T03:10Z',null,'''quoted','°C'),
                (@source,'history','2024-10-27','fixture.export','2024-10-27T03:15Z',null,E'\tFixture','°C'),
                (@source,'history','2024-10-27','fixture.export','2024-10-27T04:00Z',333,null,''),
                (@source,'hourly','2024-10-27','fixture.export','2024-10-27T00:30Z',444,null,'°C'),
                (@other,'history','2024-10-27','fixture.export','2024-10-27T00:30Z',555,null,'°C');
            INSERT INTO excluded_days VALUES(@source,'2024-10-26');
            """, new { source, other });
        try
        {
            var path = $"series/{source}/export?dataset=history&metric=fixture.export&from=2024-10-26&to=2024-10-27";
            using var anonymous = new HttpClient { BaseAddress = api.BaseAddress };
            using var denied = await anonymous.GetAsync(path + "&unit=%C2%B0C");
            if (denied.StatusCode != HttpStatusCode.Unauthorized)
                throw new Exception("Measurement CSV downloads require an owner session.");
            foreach (var invalid in new[] { path, path + "&unit=&unit=%C2%B0C",
                path.Replace("from=2024-10-26", "from=2024-10-28", StringComparison.Ordinal) + "&unit=" })
            {
                using var bad = await api.GetAsync(invalid);
                if (bad.StatusCode != HttpStatusCode.BadRequest)
                    throw new Exception("Reject missing or ambiguous units and reversed export dates.");
            }
            using var response = await api.GetAsync(path + "&unit=%C2%B0C");
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentType?.MediaType != "text/csv" ||
                response.Content.Headers.ContentType.CharSet != "utf-8" ||
                response.Content.Headers.ContentDisposition?.FileNameStar != "lifeline-measurements-2024-10-26-2024-10-27.csv" ||
                response.Headers.CacheControl?.NoStore != true)
                throw new Exception("A series export must be a non-cacheable UTF-8 CSV download.");
            var csv = await response.Content.ReadAsStringAsync();
            const string header = "source_id,source_label,dataset,metric,unit,reporting_day,observed_at_utc,observed_at_local,reporting_zone,value,state,value_status";
            if (!csv.StartsWith(header + "\r\n", StringComparison.Ordinal))
                throw new Exception("The CSV must have stable columns and CRLF record separators.");
            var rows = Parse(csv);
            if (rows.Count != 7 || rows.Any(row => row.Length != 12 || row[0] != source.ToString() ||
                row[1] != "'+Fixture, \"temperature\"" || row[2] != "history" || row[3] != "fixture.export" ||
                row[4] != "°C" || row[5] != "2024-10-27" || row[8] != "Europe/Amsterdam"))
                throw new Exception("CSV must select the exact source, dataset and unit and skip erased days.");
            if (rows[0][6] != "2024-10-26T22:15:00.0000000+00:00" || rows[0][10] != "Café, \"open\"\r\nNext line" ||
                rows[1][7] != "2024-10-27T02:30:00.0000000+02:00" || rows[1][9] != "-12.5" ||
                rows[2][7] != "2024-10-27T02:30:00.0000000+01:00" || rows[2][10] != "'=Fixture" ||
                rows[3][9] != "" || rows[5][10] != "''quoted" || rows[6][10] != "'\tFixture" ||
                !rows.Select(row => row[11]).SequenceEqual(new[] { "state", "numeric", "state", "non_finite", "missing", "state", "state" }))
                throw new Exception("CSV must preserve offsets, numbers, text escaping and missing-value status.");
            var unitless = Parse(await api.GetStringAsync(path + "&unit="));
            if (unitless.Count != 1 || unitless[0][4] != "" || unitless[0][9] != "333")
                throw new Exception("An empty unit must select only readings recorded without a unit.");
        }
        finally
        {
            await sql.ExecuteAsync("""
                DELETE FROM excluded_days WHERE source_id=@source;
                DELETE FROM sources WHERE id=@source OR id=@other;
                """, new { source, other });
        }
        Console.WriteLine("OK owner CSV export preserves exact series, source days, repeated hour offsets, text and quality");
    }

    static List<string[]> Parse(string csv)
    {
        using var parser = new TextFieldParser(new MemoryStream(Encoding.UTF8.GetBytes(csv))) { TrimWhiteSpace = false };
        parser.SetDelimiters(",");
        _ = parser.ReadFields();
        var rows = new List<string[]>();
        while (!parser.EndOfData)
            rows.Add(parser.ReadFields()!);
        return rows;
    }
}
