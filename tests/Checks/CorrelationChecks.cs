using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Life;
using Npgsql;

static class CorrelationChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql, Guid garmin, Guid ha)
    {
        await sql.ExecuteAsync(
            """
            INSERT INTO nights(source_id,day,seconds,score)
            SELECT @garmin,date '2015-01-01'+i,60*(360+i/3%7),80 FROM generate_series(0,34) i;
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT @garmin,'heart',d,'heart.rest',d::timestamp AT TIME ZONE 'UTC',50+(i-1)/3%7,'bpm'
            FROM (SELECT i,date '2015-01-01'+i d FROM generate_series(1,34) i) dates;
            """,
            new { garmin }
        );
        const string range = "end=2015-02-04&days=35&lag=1";
        const string pair = "analyses/correlation?x=sleep&y=rest&" + range;
        var summary = await api.GetFromJsonAsync<JsonElement>(pair);
        if (
            summary.TryGetProperty("points", out _)
            || summary.GetProperty("n").GetInt32() != 34
            || summary.GetProperty("rho").GetDouble() != 1
            || summary.GetProperty("interval").GetProperty("lower").GetDouble() != 1
        )
            throw new Exception(
                "Aggregate reports must pair by calendar day and preserve dependence in the block interval."
            );
        await CheckExactRelease(api, new
        {
            tool = "compute_correlation",
            selection = "/" + pair,
            result = summary,
        });
        var matrix = await api.GetFromJsonAsync<JsonElement>(
            "analyses/correlation-matrix?" + range
        );
        var cells = matrix.GetProperty("cells").EnumerateArray().ToArray();
        JsonElement Cell(string x, string y) =>
            cells.Single(cell =>
                cell.GetProperty("x").GetString() == x && cell.GetProperty("y").GetString() == y
            );
        if (
            cells.Length != 16
            || Cell("rest", "sleep").GetProperty("rho").GetDouble() >= 1
            || Cell("sleep", "rest").GetProperty("rho").GetDouble() != 1
            || Cell("score", "score").GetProperty("rho").ValueKind != JsonValueKind.Null
            || Cell("hrv", "sleep").GetProperty("missing").GetInt32() != 34
        )
            throw new Exception(
                "The matrix must distinguish lag direction, constant series and missing observations."
            );
        var sameDay = await api.GetFromJsonAsync<JsonElement>(pair.Replace("lag=1", "lag=0"));
        if (sameDay.GetProperty("rho").GetDouble() >= 1)
            throw new Exception("A same-day report must not shift measurements.");
        await sql.ExecuteAsync(
            """
            DELETE FROM points WHERE source_id=@garmin AND day='2015-01-09' AND metric='heart.rest';
            INSERT INTO nights(source_id,day,seconds) VALUES (@ha,'2015-01-17',22000);
            """,
            new { garmin, ha }
        );
        var detailed = await api.GetFromJsonAsync<JsonElement>(pair + "&detail=true");
        var points = detailed.GetProperty("points").EnumerateArray().ToArray();
        var result = detailed.GetProperty("summary");
        if (
            points.Length != 32
            || result.GetProperty("missing").GetInt32() != 2
            || result.GetProperty("interval").ValueKind != JsonValueKind.Null
            || points.Any(p => p.GetProperty("xDay").GetString() is "2015-01-08" or "2015-01-17")
            || points.Any(p =>
                p.GetProperty("xDay").Deserialize<DateOnly>().AddDays(1)
                != p.GetProperty("yDay").Deserialize<DateOnly>()
            )
            || points[0].GetProperty("x").GetInt32() != 360
            || points[0].GetProperty("y").GetInt32() != 50
        )
            throw new Exception(
                "Missing or ambiguous readings must leave calendar gaps and the scatter plot must retain the original dates and display units."
            );
        var shortSeries = await api.GetFromJsonAsync<JsonElement>(
            "analyses/correlation?end=2015-02-04&days=7&lag=5&x=sleep&y=rest"
        );
        if (
            shortSeries.GetProperty("rho").ValueKind != JsonValueKind.Null
            || (
                await api.GetAsync("analyses/correlation-matrix?end=2015-02-04&days=7&lag=8")
            ).StatusCode != HttpStatusCode.BadRequest
        )
            throw new Exception(
                "Correlation reports must enforce the minimum sample and lag limits."
            );
        await CheckSelectedSeries(api, sql, garmin, ha);
        Console.WriteLine(
            "OK lagged recovery and configurable matrices, dated scatter pairs, block uncertainty and aggregate-only output"
        );
    }

    static async Task CheckSelectedSeries(HttpClient api, NpgsqlConnection sql, Guid garmin, Guid ha)
    {
        await sql.ExecuteAsync("""
            WITH days AS (SELECT date '2014-10-21'+i d,i FROM generate_series(0,8) i)
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT s.source,s.dataset,d,'fixture.correlation',d::timestamp AT TIME ZONE 'Europe/Amsterdam'
                + s.hours * interval '1 hour', s.reading,s.unit FROM days
            CROSS JOIN LATERAL (VALUES
                (@ha,'history',0,i-1,''),(@ha,'history',1,i+1,''),
                (@ha,'history',2,80,'F'),(@ha,'hourly',3,90,''),(@garmin,'history',4,1-i,'')
            ) s(source,dataset,hours,reading,unit);
            INSERT INTO nights(source_id,day,seconds) SELECT @garmin,date '2014-10-21'+i,60*(350+i)
                FROM generate_series(0,8) i;
            INSERT INTO excluded_days VALUES(@ha,date '2014-10-24');
            """, new { garmin, ha });
        var first = new { source = ha, dataset = "history", metric = "fixture.correlation", unit = "" };
        var second = first with { source = garmin };
        async Task<JsonElement> Report(object y)
        {
            using var response = await api.PostAsJsonAsync("analyses/series-correlation",
                new { end = "2014-10-29", days = 9, lag = 1, x = first, y });
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        var cross = await Report(second);
        var summary = cross.Child("summary");
        var points = cross.Child("points");
        if (summary.Number("n") != 7 || summary.Number("missing") != 1 || summary.Number("rho") != -1
            || points[0].Number("x") != 0 || points[0].Number("y") != 0
            || points[4].String("xDay") != "2014-10-26" || points[4].String("yDay") != "2014-10-27"
            || summary.Child("interval").ValueKind != JsonValueKind.Null)
            throw new Exception("Cross-source correlations must isolate units and datasets, preserve zeros and shift by calendar days across DST.");

        var preview = new
        {
            tool = "compute_correlation", selection = "series-correlation",
            result = new
            {
                x = "Fixture bedroom temperature", y = "Fixture recovery series",
                from = summary.String("from"), end = summary.String("end"), lag = summary.Child("lag"),
                zone = summary.String("zone"), method = summary.String("method"),
                n = summary.Child("n"), missing = summary.Child("missing"), rho = summary.Child("rho"),
                interval = summary.Child("interval"),
            },
        };
        await CheckExactRelease(api, preview);
        foreach (Action<JsonObject> change in new Action<JsonObject>[]
        {
            report => report["points"] = JsonNode.Parse(points.GetRawText()),
            report => report["result"]!["points"] = JsonNode.Parse(points.GetRawText()),
            report => report["result"]!["sourceId"] = ha.ToString(),
            report => report["result"]!["X"] = "Unreviewed title",
            report => { report["result"]!["n"] = 4; report["result"]!["missing"] = 4; },
            report => report["result"]!["rho"] = -2,
            report => report["result"]!["method"] = "unknown",
            report => report["result"]!["interval"] = new JsonObject
            {
                ["lower"] = -1, ["upper"] = -0.75, ["blockDays"] = 7, ["replicates"] = 1000,
            },
            report => report["selection"] = "/analyses/correlation?detail=true",
        })
        {
            var invalidPreview = JsonSerializer.SerializeToNode(preview)!.AsObject();
            change(invalidPreview);
            using var invalidRelease = await api.PostAsJsonAsync("shares", new { tool = preview.tool, result = invalidPreview });
            if (invalidRelease.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("An aggregate correlation release must reject extra fields and invalid summaries.");
        }

        var recovery = await Report(new { recovery = "sleep" });
        if (recovery.Child("summary").Number("rho") != 1 || recovery.Child("points")[0].Number("y") != 351)
            throw new Exception("Recovery outcomes must pair with selected source medians in display units.");
        var invalid = await api.PostAsJsonAsync("analyses/series-correlation", new {
            end = "2014-10-29", days = 9, lag = 1, x = first, y = new { recovery = "hrv", source = garmin }
        });
        if (invalid.StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("A correlation axis must identify exactly one metric.");

        await sql.ExecuteAsync("""
            DELETE FROM points WHERE source_id=@garmin AND day='2014-10-21' AND metric='fixture.correlation'
            """, new { garmin });
        object sleep = new { recovery = "sleep" };
        object[] axes = [first, second, sleep, first with { unit = "F" }];
        const string matrixPath = "analyses/series-correlation-matrix";
        async Task<JsonElement> Matrix(int lag)
        {
            using var response = await api.PostAsJsonAsync(matrixPath, new { axes, end = "2014-10-29", days = 9, lag });
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        static JsonElement At(JsonElement report, int row, int column) =>
            report.Child("cells").EnumerateArray().Single(cell => cell.Number("row") == row && cell.Number("column") == column);

        var directed = await Matrix(1);
        if (directed.TryGetProperty("points", out _) || directed.Child("cells").GetArrayLength() != 16
            || directed.String("from") != "2014-10-21" || directed.Number("lag") != 1
            || At(directed, 0, 1).Number("n") != 7 || At(directed, 0, 1).Number("rho") != -1
            || At(directed, 1, 0).Number("n") != 6 || At(directed, 1, 0).Number("missing") != 2
            || At(directed, 0, 2).Number("rho") != 1 || At(directed, 2, 3).Child("rho").ValueKind != JsonValueKind.Null)
            throw new Exception("The mixed matrix must preserve lag direction, unit filters, constant-series gaps and aggregate-only output.");

        var unshifted = await Matrix(0);
        if (At(unshifted, 0, 1).Number("n") != 7 || At(unshifted, 1, 0).Number("n") != 7
            || At(unshifted, 0, 1).Number("rho") != At(unshifted, 1, 0).Number("rho"))
            throw new Exception("With zero lag, the two ordered cells must pair the same days.");

        foreach (var selection in new object[][] { [first], [first, first], [first, second, sleep, new { recovery = "score" },
            new { recovery = "hrv" }, new { recovery = "rest" }, first with { unit = "F" }] })
        {
            using var rejected = await api.PostAsJsonAsync(matrixPath,
                new { axes = selection, end = "2014-10-29", days = 9, lag = 0 });
            if (rejected.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("The matrix must reject duplicate signals and selections outside its two-to-six bounds.");
        }

        using var guest = new HttpClient { BaseAddress = api.BaseAddress };
        guest.DefaultRequestHeaders.Add("X-Life-Request", "1");
        using var denied = await guest.PostAsJsonAsync(matrixPath, new { axes, end = "2014-10-29", days = 9, lag = 0 });
        if (denied.StatusCode != HttpStatusCode.Unauthorized)
            throw new Exception("The correlation matrix must require an owner session.");
    }

    internal static async Task CheckExactRelease(HttpClient api, object preview)
    {
        const string tool = "compute_correlation";
        using var approval = await api.PostAsJsonAsync("shares", new { tool, result = preview });
        approval.EnsureSuccessStatusCode();
        var grant = (await approval.Content.ReadFromJsonAsync<JsonElement>()).String("grant");
        using var payload = await api.PostAsJsonAsync("shares/redeem", new { tool, grant });
        payload.EnsureSuccessStatusCode();
        if (!JsonElement.DeepEquals(await payload.Content.ReadFromJsonAsync<JsonElement>(),
            JsonSerializer.SerializeToElement(preview, Database.Json)))
            throw new Exception("The correlation release must match the reviewed summary exactly.");
        using var used = await api.PostAsJsonAsync("shares/redeem", new { tool, grant });
        if (used.StatusCode != HttpStatusCode.NotFound)
            throw new Exception("A correlation release may be used only once.");
    }
}
