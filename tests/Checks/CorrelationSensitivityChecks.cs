using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Npgsql;

static class CorrelationSensitivityChecks
{
    const string PairPath = "analyses/series-correlation";

    internal static async Task Run(HttpClient api, NpgsqlConnection sql, Guid ha)
    {
        var illness = Guid.NewGuid();
        var vacation = Guid.NewGuid();
        await sql.ExecuteAsync("""
            INSERT INTO points(source_id,dataset,metric,unit,day,observed_at,value)
            SELECT @ha,'history','fixture.sensitivity.x','',date '2015-10-24'+i,timestamptz '2015-10-24T12:00Z'+i*interval '1 day',i
            FROM generate_series(0,11) i WHERE i<>9;
            INSERT INTO points(source_id,dataset,metric,unit,day,observed_at,value)
            SELECT @ha,'history','fixture.sensitivity.y','',date '2015-10-24'+i,timestamptz '2015-10-24T12:00Z'+i*interval '1 day',
                CASE i WHEN 1 THEN -2 WHEN 2 THEN 16 WHEN 3 THEN 15 WHEN 4 THEN 14 ELSE i-1 END
            FROM generate_series(1,11) i;
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            VALUES(@illness,'journal.illness',1,'2015-10-25T02:25:00+02:00',now(),'Europe/Amsterdam',
                    '{"last_day":"2015-10-26"}','fixture'),
                (@vacation,'journal.vacation',1,'2015-10-26T05:30Z',now(),'America/New_York',
                    '{"last_day":"2015-10-26"}','fixture');
            """, new { ha, illness, vacation });
        var x = new { source = ha, dataset = "history", metric = "fixture.sensitivity.x", unit = "" };
        var y = x with { metric = "fixture.sensitivity.y" };
        async Task<JsonElement> Pair(bool includeJournalPeriods, int days = 12, string end = "2015-11-04")
        {
            using var response = await api.PostAsJsonAsync(PairPath, new { x, y, end, days, lag = 1, includeJournalPeriods });
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        try
        {
            using var anonymous = new HttpClient { BaseAddress = api.BaseAddress };
            using var request = new HttpRequestMessage(HttpMethod.Post, PairPath)
            {
                Content = JsonContent.Create(new { x, y, end = "2015-11-04", days = 12, lag = 1, includeJournalPeriods = true }),
            };
            request.Headers.Add("X-Life-Request", "1");
            using var denied = await anonymous.SendAsync(request);
            if (denied.StatusCode != HttpStatusCode.Unauthorized)
                throw new Exception("Journal period sensitivity must require the owner session.");
            var baseline = await Pair(false);
            var report = await Pair(true);
            if (baseline.TryGetProperty("sensitivity", out _) ||
                !JsonElement.DeepEquals(baseline.GetProperty("summary"), report.GetProperty("summary")) ||
                !JsonElement.DeepEquals(baseline.GetProperty("points"), report.GetProperty("points")) ||
                baseline.GetProperty("summary").GetProperty("missing").GetInt32() != 1)
                throw new Exception("Opting into the sensitivity analysis must retain the original summary and its dated pairs.");
            var sensitivity = report.GetProperty("sensitivity");
            Check(sensitivity, "withoutIllness", 7, 3, 0.25);
            Check(sensitivity, "withoutVacation", 7, 3, 1);
            Check(sensitivity, "withoutEither", 6, 4, 1);
            Check((await Pair(true, 9, "2015-11-01")).GetProperty("sensitivity"), "withoutEither", 4, 4, null);
            await sql.ExecuteAsync("UPDATE entries SET deleted=true WHERE id=@vacation", new { vacation });
            sensitivity = (await Pair(true)).GetProperty("sensitivity");
            Check(sensitivity, "withoutVacation", 10, 0, -1.0 / 33);
            Check(sensitivity, "withoutEither", 7, 3, 0.25);
        }
        finally
        {
            await sql.ExecuteAsync("""
                DELETE FROM entries WHERE id=@illness OR id=@vacation;
                DELETE FROM points WHERE source_id=@ha AND metric IN ('fixture.sensitivity.x','fixture.sensitivity.y');
                """, new { ha, illness, vacation });
        }
        Console.WriteLine("OK correlation sensitivity respects both lag endpoints, overlapping periods, time zones and sparse filtered samples");
    }

    static void Check(JsonElement report, string name, int n, int excluded, double? rho)
    {
        var row = report.GetProperty(name);
        var observed = row.GetProperty("rho");
        if (row.GetProperty("n").GetInt32() != n || row.GetProperty("excluded").GetInt32() != excluded ||
            (rho.HasValue ? Math.Abs(observed.GetDouble() - rho.Value) > 1e-10 : observed.ValueKind != JsonValueKind.Null))
            throw new Exception($"The {name} row must recalculate ranks and count only excluded usable pairs.");
    }
}
