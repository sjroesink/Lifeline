using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Npgsql;

static class PeriodReportChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql, Guid garmin, Guid ha)
    {
        await sql.ExecuteAsync(
            """
            INSERT INTO nights(source_id,day,seconds) SELECT @garmin,date '2012-02-24'+i,60*(300+i) FROM generate_series(0,12) i;
            INSERT INTO nights(source_id,day,seconds) VALUES (@ha,'2012-03-01',12000);
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT @garmin,'hrv',d,'hrv.night',d::timestamp AT TIME ZONE 'UTC',41,'ms'
            FROM (SELECT date '2012-03-02'+i d FROM generate_series(0,3) i) dates;
            """,
            new { garmin, ha }
        );
        const string selected = "analyses/periods?from=2012-03-01&to=2012-03-07";
        var result = await api.GetFromJsonAsync<JsonElement>(
            selected + "&referenceFrom=2012-02-24&referenceTo=2012-02-29"
        );
        JsonElement Metric(JsonElement period, string key) =>
            period
                .GetProperty("metrics")
                .EnumerateArray()
                .Single(m => m.GetProperty("key").GetString() == key);
        var earlier = result.GetProperty("reference");
        var sleep = Metric(result.GetProperty("selected"), "sleep");
        var hrv = Metric(result.GetProperty("selected"), "hrv");
        if (
            earlier.GetProperty("days").GetInt32() != 6
            || Metric(earlier, "sleep").GetProperty("median").GetDouble() != 302.5
            || sleep.GetProperty("median").GetDouble() != 309.5
            || sleep.GetProperty("mean").GetDouble() != 309.5
            || sleep.GetProperty("missing").GetInt32() != 1
            || result.GetProperty("differences")[0].GetProperty("medianChange").GetDouble() != 7
            || hrv.GetProperty("n").GetInt32() != 4
            || hrv.GetProperty("median").ValueKind != JsonValueKind.Null
            || hrv.GetProperty("mean").ValueKind != JsonValueKind.Null
        )
            throw new Exception(
                "Period statistics must use inclusive calendar days, skip ambiguous observations and suppress sparse estimates."
            );
        var summary = await api.GetFromJsonAsync<JsonElement>(selected);
        var fields = new HashSet<string> { "key", "unit", "n", "missing", "median", "mean" };
        if (
            summary.GetProperty("reference").ValueKind != JsonValueKind.Null
            || summary.GetProperty("differences").ValueKind != JsonValueKind.Null
            || !summary
                .GetProperty("selected")
                .GetProperty("metrics")
                .EnumerateArray()
                .All(m => fields.SetEquals(m.EnumerateObject().Select(p => p.Name)))
        )
            throw new Exception("A period summary must return aggregate metrics only.");
        foreach (
            var query in new[]
            {
                selected + "&referenceTo=2012-02-29",
                selected + "&referenceFrom=2012-02-25&referenceTo=2012-03-01",
                "analyses/periods?from=2012-01-01&to=2013-01-01",
            }
        )
            if ((await api.GetAsync(query)).StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Invalid or overlapping reports must be rejected.");
        Console.WriteLine(
            "OK unequal calendar periods, leap day, duplicate readings, bounded aggregate-only summaries and sparse estimates"
        );
    }
}
