using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Npgsql;

static class DailyChangeCorrelationChecks
{
    const string PairPath = "analyses/series-correlation";

    internal static async Task Run(HttpClient api, NpgsqlConnection sql, Guid ha)
    {
        await sql.ExecuteAsync("""
            INSERT INTO points(source_id,dataset,metric,unit,day,observed_at,value)
            SELECT @ha,'history','fixture.changes.' || metric,'',date '2015-10-24'+i,
                timestamptz '2015-10-24T12:00Z'+i*interval '1 day',value
            FROM generate_series(0,15) i
            CROSS JOIN LATERAL (VALUES ('x',i*(i+1)/2,i<>4),('y',20*i-i*(i-1)/2,i<>11),('linear',5*i,true)) v(metric,value,present)
            WHERE present;
            INSERT INTO excluded_days VALUES(@ha,'2015-10-30');
            """, new { ha });
        var x = new { source = ha, dataset = "history", metric = "fixture.changes.x", unit = "" };
        var y = x with { metric = "fixture.changes.y" };
        async Task<JsonElement> Pair(object right, bool includeDailyChanges, int days = 16, int lag = 2,
            bool includeJournalPeriods = false)
        {
            using var response = await api.PostAsJsonAsync(PairPath, new
            {
                x, y = right, end = "2015-11-08", days, lag, includeDailyChanges, includeJournalPeriods,
            });
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        try
        {
            var baseline = await Pair(y, false);
            var report = await Pair(y, true);
            if (baseline.TryGetProperty("dailyChanges", out _) ||
                !JsonElement.DeepEquals(baseline.GetProperty("summary"), report.GetProperty("summary")) ||
                !JsonElement.DeepEquals(baseline.GetProperty("points"), report.GetProperty("points")) ||
                report.GetProperty("summary").GetProperty("n").GetInt32() != 11)
                throw new Exception("Opting into daily changes must preserve the original level report.");
            var comparison = report.GetProperty("dailyChanges");
            if (comparison.GetProperty("method").GetString() != "spearman-matched-first-differences-v1" ||
                comparison.GetProperty("n").GetInt32() != 7 || comparison.GetProperty("missing").GetInt32() != 6 ||
                comparison.GetProperty("levelRho").GetDouble() != 1 || comparison.GetProperty("changeRho").GetDouble() != -1)
                throw new Exception("Changing in the same direction over time can coincide with opposite daily changes.");
            var points = comparison.GetProperty("points").EnumerateArray().ToArray();
            var daysFromStart = new[] { 1, 2, 3, 8, 11, 12, 13 };
            if (points.Length != daysFromStart.Length)
                throw new Exception("The daily changes must have one point per comparable pair.");
            var from = new DateOnly(2015, 10, 24);
            foreach (var (point, offset) in points.Zip(daysFromStart))
            {
                if (DateOnly.Parse(point.GetProperty("xDay").GetString()!) != from.AddDays(offset) ||
                    DateOnly.Parse(point.GetProperty("yDay").GetString()!) != from.AddDays(offset + 2) ||
                    point.GetProperty("x").GetDouble() != offset || point.GetProperty("y").GetDouble() != 19 - offset)
                    throw new Exception("Daily changes must preserve the lag and require all four dates across both axes.");
            }
            var both = await Pair(y, true, includeJournalPeriods: true);
            if (!both.TryGetProperty("sensitivity", out _) || !JsonElement.DeepEquals(comparison, both.GetProperty("dailyChanges")))
                throw new Exception("Journal period and daily change comparisons must operate independently.");
            var constant = (await Pair(x with { metric = "fixture.changes.linear" }, true)).GetProperty("dailyChanges");
            if (constant.GetProperty("n").GetInt32() < 5 || constant.GetProperty("levelRho").GetDouble() != 1 ||
                constant.GetProperty("changeRho").ValueKind != JsonValueKind.Null)
                throw new Exception("A constant daily change must not produce a coefficient even when the daily levels correlate.");
            var empty = (await Pair(y, true, days: 7, lag: 7)).GetProperty("dailyChanges");
            if (empty.GetProperty("n").GetInt32() != 0 || empty.GetProperty("missing").GetInt32() != 0 ||
                empty.GetProperty("levelRho").ValueKind != JsonValueKind.Null || empty.GetProperty("changeRho").ValueKind != JsonValueKind.Null)
                throw new Exception("A lag spanning the entire selection must not yield negative coverage.");
            using var invalid = await api.PostAsJsonAsync(PairPath, new
            {
                x, y = new { headache = true }, end = "2015-11-08", days = 16, lag = 2, includeDailyChanges = true,
            });
            if (invalid.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Daily changes require numeric axes rather than symptom classifications.");
        }
        finally
        {
            await sql.ExecuteAsync("""
                DELETE FROM points WHERE source_id=@ha AND metric IN ('fixture.changes.x','fixture.changes.y','fixture.changes.linear');
                DELETE FROM excluded_days WHERE source_id=@ha AND day='2015-10-30';
                """, new { ha });
        }
        Console.WriteLine("OK matched level and daily-change correlations preserve lag, gaps and erased days and suppress constant changes");
    }
}
