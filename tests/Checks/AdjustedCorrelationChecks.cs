using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Npgsql;

static class AdjustedCorrelationChecks
{
    const string PairPath = "analyses/series-correlation";

    internal static async Task Run(HttpClient api, NpgsqlConnection sql, Guid ha, Guid garmin)
    {
        await sql.ExecuteAsync("""
            INSERT INTO points(source_id,dataset,metric,unit,day,observed_at,value)
            SELECT source,'history','fixture.control.' || metric,'',date '2013-10-25'+i,
                timestamptz '2013-10-25T12:00Z'+i*interval '1 day',value
            FROM generate_series(0,17) i
            CROSS JOIN LATERAL (VALUES
                (@ha,'x',i,i<16 AND i NOT IN (5,13)),
                (@ha,'y',CASE WHEN i<10 THEN 9-i ELSE 25-i END,i>=2),
                (@garmin,'control',i/8,i<>3),
                (@ha,'constant',1,true),
                (@ha,'duplicate-ranks',100+i,true)
            ) v(source,metric,value,present)
            WHERE present;
            INSERT INTO excluded_days VALUES(@garmin,'2013-11-05');
            """, new { ha, garmin });

        var x = new { source = ha, dataset = "history", metric = "fixture.control.x", unit = "" };
        var y = x with { metric = "fixture.control.y" };
        var controlAxis = x with { source = garmin, metric = "fixture.control.control" };
        object Query(object? axis = null, bool onOutcomeDay = false, int days = 18) => new
        {
            x, y, end = "2013-11-11", days, lag = 2,
            control = axis == null ? null : new { axis, onOutcomeDay },
        };
        async Task<JsonElement> Run(object query)
        {
            using var response = await api.PostAsJsonAsync(PairPath, query);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }

        try
        {
            var baseline = await Run(Query());
            var withControl = await Run(Query(controlAxis));
            if (baseline.TryGetProperty("adjustment", out _) ||
                !JsonElement.DeepEquals(baseline.GetProperty("summary"), withControl.GetProperty("summary")) ||
                !JsonElement.DeepEquals(baseline.GetProperty("points"), withControl.GetProperty("points")))
                throw new Exception("Opting into adjustment must preserve the baseline report and original pairs.");
            var adjustment = withControl.GetProperty("adjustment");
            if (adjustment.GetProperty("method").GetString() != "partial-spearman-single-control-v1" ||
                adjustment.GetProperty("n").GetInt32() != 12 || adjustment.GetProperty("missingControl").GetInt32() != 2 ||
                Math.Abs(adjustment.GetProperty("unadjustedRho").GetDouble() - 73.0 / 143) > 1e-12 ||
                Math.Abs(adjustment.GetProperty("adjustedRho").GetDouble() + 1) > 1e-12)
                throw new Exception("Tied control groups must reverse the synthetic relationship on the complete sample.");

            var dates = new DateOnly(2013, 10, 25);
            var xDayOffsets = Enumerable.Range(0, 16).Except([3, 5, 11, 13]).ToArray();
            var points = adjustment.GetProperty("points").EnumerateArray().ToArray();
            if (points.Length != xDayOffsets.Length)
                throw new Exception("The adjusted report must contain one control value for each complete pair.");
            foreach (var (point, offset) in points.Zip(xDayOffsets))
            {
                if (DateOnly.Parse(point.GetProperty("xDay").GetString()!) != dates.AddDays(offset) ||
                    DateOnly.Parse(point.GetProperty("yDay").GetString()!) != dates.AddDays(offset + 2) ||
                    !JsonElement.DeepEquals(point.GetProperty("xDay"), point.GetProperty("controlDay")) ||
                    point.GetProperty("control").GetDouble() != offset / 8)
                    throw new Exception("An exposure-day control must follow each first date and skip missing or erased controls.");
            }

            var outcomeSample = (await Run(Query(controlAxis, onOutcomeDay: true))).GetProperty("adjustment");
            if (!outcomeSample.GetProperty("points").EnumerateArray().All(point =>
                    JsonElement.DeepEquals(point.GetProperty("controlDay"), point.GetProperty("yDay"))) ||
                !outcomeSample.GetProperty("points").EnumerateArray().Any(point => point.GetProperty("x").GetDouble() == 3))
                throw new Exception("An outcome-day control must follow each second date and use the matching sample.");

            foreach (var metric in new[] { "constant", "duplicate-ranks" })
            {
                var degenerate = (await Run(Query(x with { metric = "fixture.control." + metric }))).GetProperty("adjustment");
                if (degenerate.GetProperty("adjustedRho").ValueKind != JsonValueKind.Null ||
                    degenerate.GetProperty("unadjustedRho").ValueKind != JsonValueKind.Number)
                    throw new Exception("A flat control or an exactly predicted rank must suppress only the adjusted coefficient.");
            }
            var shortSample = (await Run(Query(controlAxis, days: 7))).GetProperty("adjustment");
            if (shortSample.GetProperty("minimumPairs").GetInt32() != 10 ||
                shortSample.GetProperty("adjustedRho").ValueKind != JsonValueKind.Null ||
                shortSample.GetProperty("unadjustedRho").ValueKind != JsonValueKind.Null)
                throw new Exception("Matched coefficients must be withheld below the minimum complete sample.");

            using var duplicate = await api.PostAsJsonAsync(PairPath, Query(x));
            using var symptom = await api.PostAsJsonAsync(PairPath, Query(new { headache = true }));
            if (duplicate.StatusCode != HttpStatusCode.BadRequest || symptom.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("The control must be a distinct numeric series.");
        }
        finally
        {
            await sql.ExecuteAsync("""
                DELETE FROM points WHERE source_id IN (@ha,@garmin) AND metric LIKE 'fixture.control.%';
                DELETE FROM excluded_days WHERE source_id=@garmin AND day='2013-11-05';
                """, new { ha, garmin });
        }
        Console.WriteLine("OK partial Spearman uses the same complete pairs, applies the control date, and suppresses degenerate or small samples");
    }
}
