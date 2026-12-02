using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Npgsql;

static class CoverageReportChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql, Guid source, Guid other)
    {
        await sql.ExecuteAsync(
            """
            INSERT INTO source_windows(source_id,dataset,day,record_count) VALUES
                (@source,'history','2011-06-01',6),(@source,'history','2011-06-02',0),(@source,'hourly','2011-06-02',7),
                (@source,'history','2011-06-03',0),(@source,'hourly-unsupported','2011-06-03',0),(@source,'history','2011-06-04',0),
                (@source,'history','2011-06-05',8),(@other,'sleep','2011-06-06',4);
            INSERT INTO excluded_days(source_id,day) VALUES(@source,'2011-06-05');
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            VALUES(@source,'live','2011-06-06','environment','2011-06-06T15:00Z',18,'°C');
            """,
            new { source, other }
        );
        const string query = "/coverage/summary?from=2011-06-01&to=2011-06-07";
        var report = await api.GetFromJsonAsync<JsonElement>("connections/" + source + query);
        var counts = report.GetProperty("counts");
        var datasets = report.GetProperty("datasets").EnumerateArray().ToArray();
        var history = datasets.Single(d => d.GetProperty("dataset").GetString() == "history");
        if (
            counts.GetProperty("populated").GetInt32() != 2
            || counts.GetProperty("unsupported").GetInt32() != 1
            || counts.GetProperty("empty").GetInt32() != 1
            || counts.GetProperty("unimported").GetInt32() != 2
            || counts.GetProperty("excluded").GetInt32() != 1
            || datasets.Length != 3
            || history.GetProperty("records").GetInt32() != 6
            || history.GetProperty("empty").GetInt32() != 3
        )
            throw new Exception(
                "Coverage must count each day once, distinguish window states, and exclude other sources and erased records."
            );
        if (
            (await api.GetAsync("connections/" + Guid.NewGuid() + query)).StatusCode
                != HttpStatusCode.NotFound
            || (
                await api.GetAsync(
                    "connections/" + source + "/coverage/summary?from=2011-06-01&to=2013-01-01"
                )
            ).StatusCode != HttpStatusCode.BadRequest
        )
            throw new Exception("Coverage reports must be bounded and source-specific.");
        var release = await api.PostAsJsonAsync(
            "shares",
            new { tool = "get_coverage", result = report }
        );
        release.EnsureSuccessStatusCode();
        var grant = (await release.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("grant")
            .GetString();
        if (
            (
                await api.PostAsJsonAsync("shares/redeem", new { tool = "get_series", grant })
            ).StatusCode != HttpStatusCode.NotFound
        )
            throw new Exception("A coverage grant must not release measurements.");
        var approved = await api.PostAsJsonAsync(
            "shares/redeem",
            new { tool = "get_coverage", grant }
        );
        approved.EnsureSuccessStatusCode();
        if (
            !JsonElement.DeepEquals(await approved.Content.ReadFromJsonAsync<JsonElement>(), report)
        )
            throw new Exception("The coverage grant must return the approved report unchanged.");
        Console.WriteLine(
            "OK coverage distinguishes erased, empty, unsupported, missing and populated windows; grants contain only the selected source summary"
        );
    }
}
