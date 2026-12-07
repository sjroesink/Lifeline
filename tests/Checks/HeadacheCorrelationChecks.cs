using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Life;
using Npgsql;

static class HeadacheCorrelationChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql, Guid garmin)
    {
        await sql.ExecuteAsync("""
            INSERT INTO nights(source_id,day,seconds)
            SELECT @garmin,date '2019-10-26'+i,CASE WHEN i+1 IN (1,2,4,6,8,10) THEN 28800 ELSE 21600 END
            FROM generate_series(0,14) i WHERE i<>12;
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            VALUES(gen_random_uuid(),'headache',1,timestamptz '2019-10-27T02:20:00+02:00',now(),'Europe/Amsterdam',
                '{"end":"2019-10-29T00:00:00+01:00"}','headache-correlation-fixture');
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            SELECT gen_random_uuid(),'headache',1,(date '2019-10-26'+i+time '12:00') AT TIME ZONE 'Europe/Amsterdam',
                now(),'Europe/Amsterdam','{}','headache-correlation-fixture' FROM unnest(ARRAY[4,6,8,10,12]) i;
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            SELECT gen_random_uuid(),'journal.headache_free',1,(date '2019-10-26'+i+time '13:00') AT TIME ZONE report_zone,
                now(),report_zone,jsonb_build_object('day',date '2019-10-26'+i),'headache-correlation-fixture'
            FROM (VALUES (3,'Europe/Amsterdam'),(5,'Europe/Amsterdam'),(7,'Europe/Amsterdam'),(9,'Europe/Amsterdam'),
                         (11,'Europe/Amsterdam'),(12,'Europe/Amsterdam'),(13,'Europe/Amsterdam'),(14,'UTC')) AS confirmed(i,report_zone);
            """, new { garmin });
        const string end = "2019-11-10";
        const int days = 16, lag = 1;
        var sleep = new { recovery = "sleep" };
        var headache = new { headache = true };
        async Task<JsonElement> Pair(object x, object y, int offset = lag)
        {
            using var response = await api.PostAsJsonAsync("analyses/series-correlation", new { x, y, end, days, lag = offset });
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        var report = await Pair(sleep, headache);
        var summary = report.Child("summary");
        var coverage = summary.Child("headacheY");
        var points = report.Child("points").EnumerateArray().ToArray();
        if (summary.String("method") != Correlations.HeadacheMethod || summary.Number("n") != 11 || summary.Number("missing") != 4
            || summary.Number("rho") != 1 || summary.Child("interval").ValueKind != JsonValueKind.Null
            || coverage.Number("affected") != 6 || coverage.Number("confirmedFree") != 5
            || points[0].String("yDay") != "2019-10-27" || points[1].String("yDay") != "2019-10-28"
            || points[0].Number("y") != 1 || points[1].Number("y") != 1 || points[2].Number("y") != 0
            || points.Any(p => p.String("yDay") is "2019-11-07" or "2019-11-08" or "2019-11-09" or "2019-11-10"))
            throw new Exception("A lagged headache axis must keep confirmed comparison days, local episode boundaries and missing observations distinct.");

        var illness = Guid.NewGuid();
        await sql.ExecuteAsync("""
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            VALUES(@illness,'journal.illness',1,'2019-10-29T11:00Z',now(),'Europe/Amsterdam',
                '{"last_day":"2019-10-29"}','headache-correlation-fixture');
            """, new { illness });
        try
        {
            using var sensitivity = await api.PostAsJsonAsync("analyses/series-correlation", new
            {
                x = sleep, y = headache, end, days, lag, includeJournalPeriods = true,
            });
            sensitivity.EnsureSuccessStatusCode();
            var filtered = (await sensitivity.Content.ReadFromJsonAsync<JsonElement>()).Child("sensitivity").Child("withoutIllness");
            if (filtered.Number("n") != 9 || filtered.Number("excluded") != 2 || filtered.Child("rho").ValueKind != JsonValueKind.Null)
                throw new Exception("A filtered symptom correlation must still meet the supported-day minimum for both groups.");
        }
        finally
        {
            await sql.ExecuteAsync("DELETE FROM entries WHERE id=@illness", new { illness });
        }

        using var matrix = await api.PostAsJsonAsync("analyses/series-correlation-matrix", new { axes = new object[] { sleep, headache }, end, days, lag });
        matrix.EnsureSuccessStatusCode();
        var matrixReport = await matrix.Content.ReadFromJsonAsync<JsonElement>();
        var cells = matrixReport.Child("cells");
        var reversed = (await Pair(headache, sleep)).Child("summary");
        if (matrixReport.String("method") != Correlations.HeadacheMethod || cells[1].Number("rho") != 1 || cells[1].Number("n") != 11
            || cells[2].Number("n") != reversed.Number("n") || cells[2].Number("rho") != reversed.Number("rho")
            || !reversed.TryGetProperty("headacheX", out _) || reversed.TryGetProperty("headacheY", out _))
            throw new Exception("The matrix and pair report must agree on the ordered lag and headache coverage.");
        using var invalidAxis = await api.PostAsJsonAsync("analyses/series-correlation", new
        {
            x = new { recovery = "sleep", headache = true }, y = headache, end, days, lag,
        });
        if (invalidAxis.StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("A correlation axis must select exactly one kind of measurement.");

        await CheckNamedSymptom(api, sql, end, days, lag);

        await sql.ExecuteAsync("""
            UPDATE entries SET deleted=true WHERE original_hash='headache-correlation-fixture' AND type='journal.headache_free'
                AND values_json->>'day'='2019-11-06';
            """);
        var sparse = (await Pair(sleep, headache)).Child("summary");
        if (sparse.Number("rho") != null || sparse.Number("n") != 10 || sparse.Child("headacheY").Number("confirmedFree") != 4)
            throw new Exception("Fewer than five paired days in either group must suppress the coefficient after a correction.");

        var result = new { x = "Fixture sleep", y = "Fixture headache days", from = "2019-10-26", end, lag, zone = "Europe/Amsterdam",
            method = Correlations.HeadacheMethod, n = 11, missing = 4, rho = 1, interval = (object?)null,
            headacheY = new { affected = 6, confirmedFree = 5 } };
        const string tool = "compute_correlation", selection = "series-correlation";
        async Task<HttpResponseMessage> Share(object summaryResult) => await api.PostAsJsonAsync("shares", new
        {
            tool, result = new { tool, selection, result = summaryResult },
        });
        using var invalidCoverage = await Share(result with { headacheY = new { affected = 7, confirmedFree = 4 } });
        using var invalidMethod = await Share(result with { method = Correlations.SeriesMethod });
        if (invalidCoverage.StatusCode != HttpStatusCode.BadRequest || invalidMethod.StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("A reviewed correlation must use the matching method and satisfy the sample threshold for its coefficient.");
        using var approved = await Share(result);
        approved.EnsureSuccessStatusCode();
        var grant = (await approved.Content.ReadFromJsonAsync<JsonElement>()).String("grant");
        using var released = await api.PostAsJsonAsync("shares/redeem", new { tool, grant });
        released.EnsureSuccessStatusCode();
        var disclosed = (await released.Content.ReadFromJsonAsync<JsonElement>()).Child("result");
        if (!JsonElement.DeepEquals(disclosed, JsonSerializer.SerializeToElement(result)))
            throw new Exception("Only the reviewed paired counts and aggregate correlation can be released.");
        using var repeated = await api.PostAsJsonAsync("shares/redeem", new { tool, grant });
        if (repeated.StatusCode != HttpStatusCode.NotFound)
            throw new Exception("An approved headache correlation is disclosed only once.");
        Console.WriteLine("OK headache correlations use explicit symptom-free days, local boundaries, ordered lags, group thresholds and aggregate shares");
    }

    static async Task CheckNamedSymptom(HttpClient api, NpgsqlConnection sql, string end, int days, int lag)
    {
        await sql.ExecuteAsync("""
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            SELECT gen_random_uuid(),CASE WHEN type='headache' THEN 'symptom' ELSE 'journal.symptom_free' END,
                1,observed_at,recorded_at,zone,values_json||jsonb_build_object('name', CASE WHEN type='headache'
                    THEN 'Fixture dizziness' ELSE ' FIXTURE DIZZINESS ' END),'named-correlation-fixture'
            FROM entries WHERE original_hash='headache-correlation-fixture';
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            VALUES(gen_random_uuid(),'symptom',1,'2019-10-29T12:00Z',now(),'Europe/Amsterdam',
                '{"name":"Fixture unrelated symptom"}','named-correlation-fixture');
            """);
        var sleep = new { recovery = "sleep" };
        var symptom = new { symptom = " fixture Dizziness " };
        async Task<JsonElement> Pair()
        {
            using var response = await api.PostAsJsonAsync("analyses/series-correlation", new { x = sleep, y = symptom, end, days, lag });
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        var report = await Pair();
        var summary = report.Child("summary");
        var coverage = summary.Child("symptomY");
        var pairs = report.Child("points").EnumerateArray().ToArray();
        if (summary.String("method") != Correlations.SymptomMethod || summary.Number("n") != 11 || summary.Number("missing") != 4
            || summary.Number("rho") != 1 || summary.Child("interval").ValueKind != JsonValueKind.Null
            || coverage.Number("affected") != 6 || coverage.Number("confirmedFree") != 5
            || pairs[0].String("yDay") != "2019-10-27" || pairs[1].String("yDay") != "2019-10-28"
            || pairs[2].String("yDay") != "2019-10-29" || pairs[2].Number("y") != 0
            || pairs.Any(p => p.String("yDay") is "2019-11-07" or "2019-11-08" or "2019-11-09" or "2019-11-10"))
            throw new Exception("Named symptom correlations must keep matched dates, other symptoms, conflicts and unknown days distinct.");
        using var matrix = await api.PostAsJsonAsync("analyses/series-correlation-matrix", new { axes = new object[] { sleep, symptom }, end, days, lag });
        matrix.EnsureSuccessStatusCode();
        var matrixReport = await matrix.Content.ReadFromJsonAsync<JsonElement>();
        if (matrixReport.String("method") != Correlations.SymptomMethod || matrixReport.Child("cells")[1].Number("rho") != 1)
            throw new Exception("The named symptom matrix and ordered pair must use the same coefficient.");
        using var duplicate = await api.PostAsJsonAsync("analyses/series-correlation-matrix", new
        {
            axes = new[] { symptom, new { symptom = "FIXTURE DIZZINESS" } }, end, days, lag,
        });
        using var mixed = await api.PostAsJsonAsync("analyses/series-correlation", new
        {
            x = new { symptom = symptom.symptom, headache = true }, y = sleep, end, days, lag,
        });
        if (duplicate.StatusCode != HttpStatusCode.BadRequest || mixed.StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("A named symptom axis cannot be duplicated by spelling or combined with another axis selection.");

        const string tool = "compute_correlation", selection = "series-correlation";
        var aggregate = new { x = "Fixture sleep", y = "Journal symptom", from = "2019-10-26", end, lag, zone = "Europe/Amsterdam",
            method = Correlations.SymptomMethod, n = 11, missing = 4, rho = 1, interval = (object?)null,
            symptomY = new { affected = 6, confirmedFree = 5 } };
        using var invalid = await api.PostAsJsonAsync("shares", new { tool, result = new { tool, selection,
            result = aggregate with { symptomY = new { affected = 7, confirmedFree = 4 } } } });
        using var approved = await api.PostAsJsonAsync("shares", new { tool, result = new { tool, selection, result = aggregate } });
        if (invalid.StatusCode != HttpStatusCode.BadRequest || !approved.IsSuccessStatusCode)
            throw new Exception("Named symptom correlation shares must use reviewed aggregate coverage and enforce minimum group sizes.");
        var grant = (await approved.Content.ReadFromJsonAsync<JsonElement>()).String("grant");
        using var redeemed = await api.PostAsJsonAsync("shares/redeem", new { tool, grant });
        redeemed.EnsureSuccessStatusCode();
        if (!JsonElement.DeepEquals((await redeemed.Content.ReadFromJsonAsync<JsonElement>()).Child("result"),
            JsonSerializer.SerializeToElement(aggregate)))
            throw new Exception("A named symptom share must disclose exactly the reviewed aggregate.");

        await sql.ExecuteAsync("""
            UPDATE entries SET deleted=true WHERE original_hash='named-correlation-fixture' AND type='journal.symptom_free'
                AND values_json->>'day'='2019-11-06';
            """);
        var sparse = (await Pair()).Child("summary");
        if (sparse.Number("rho") != null || sparse.Child("symptomY").Number("confirmedFree") != 4)
            throw new Exception("The symptom coefficient must disappear after a correction leaves fewer than five free days.");
        Console.WriteLine("OK named symptom correlations separate episodes, explicit symptom-free days and private aggregates");
    }
}
