using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Life;
using Npgsql;

static class JournalCorrelationChecks
{
    const string PairPath = "analyses/series-correlation";
    const string MatrixPath = "analyses/series-correlation-matrix";
    const string End = "2016-11-02";
    const int Days = 9;

    internal static async Task Run(HttpClient api, NpgsqlConnection sql, Guid garmin)
    {
        await sql.ExecuteAsync("""
            INSERT INTO nights(source_id,day,seconds)
            SELECT @garmin,date '2016-10-25'+i,60*(330+i) FROM generate_series(0,8) i;
            INSERT INTO entry_types(key,version,label,fields)
            SELECT 'matrix_volume',v,'Fixture volume',jsonb_build_array(
                jsonb_build_object('key','amount','label',CASE WHEN v=4 THEN 'Remaining' ELSE 'Volume' END,
                    'kind','number','unit',CASE WHEN v=3 THEN 'L' ELSE 'ml' END))
            FROM generate_series(1,4) v;
            INSERT INTO entry_types(key,version,label,fields)
            VALUES ('matrix_rating',1,'Fixture rating','[{"key":"score","kind":"scale","label":"Score","min":1,"max":5}]'),
                ('matrix_rating',2,'Fixture rating','[{"key":"score","kind":"scale","label":"Score","min":1,"max":10}]');
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash,deleted)
            SELECT gen_random_uuid(),type,v,at::timestamptz,now(),zone,payload::jsonb,'fixture',erased FROM (VALUES
                ('matrix_volume',2,'2016-10-27T23:30Z','Europe/Amsterdam','{"amount":0}',false),
                ('matrix_volume',3,'2016-10-29T00:00Z','Europe/Amsterdam','{"amount":4}',false),
                ('matrix_volume',2,'2016-10-29T01:00Z','Europe/Amsterdam','{"amount":10}',false),
                ('matrix_volume',1,'2016-10-30T00:30Z','Europe/Amsterdam','{"amount":12}',false),
                ('matrix_volume',2,'2016-10-30T01:30Z','Europe/Amsterdam','{"amount":20}',false),
                ('matrix_volume',2,'2016-10-30T02:30Z','Europe/Amsterdam','{"amount":99}',true),
                ('matrix_volume',4,'2016-10-31T12:00Z','Europe/Amsterdam','{"amount":3}',false),
                ('matrix_volume',2,'2016-11-01T10:00Z','Europe/Amsterdam','{}',false),
                ('matrix_volume',1,'2016-11-01T11:00Z','Europe/Amsterdam','{"amount":40}',false),
                ('matrix_volume',2,'2016-11-02T10:00Z','Europe/Amsterdam','{"amount":50}',false),
                ('matrix_rating',1,'2016-10-30T00:30Z','Europe/Amsterdam','{"score":3}',false),
                ('matrix_rating',2,'2016-10-30T01:30Z','Europe/Amsterdam','{"score":9}',false),
                ('water',1,'2016-10-29T11:00Z','Europe/Amsterdam','{"ml":200}',false),
                ('water',1,'2016-10-30T00:30Z','Europe/Amsterdam','{"ml":250}',false),
                ('water',1,'2016-10-30T01:30Z','Europe/Amsterdam','{"ml":125}',false),
                ('water',1,'2016-11-01T12:00Z','Europe/Amsterdam','{"ml":200}',true),
                ('complete',1,'2016-10-29T10:00Z','Europe/Amsterdam','{"day":"2016-10-28"}',false),
                ('complete',1,'2016-10-31T10:00Z','Europe/Amsterdam','{"day":"2016-10-30"}',false),
                ('complete',1,'2016-10-31T10:00Z','UTC','{"day":"2016-10-31"}',false),
                ('complete',1,'2016-11-02T10:00Z','Europe/Amsterdam','{"day":"2016-11-01"}',false),
                ('complete',1,'2016-11-02T10:00Z','Europe/Amsterdam','{"day":"2016-11-02"}',true)
            ) e(type,v,at,zone,payload,erased);
            """, new { garmin });

        static object Journal(string type, int version, string field, string operation) =>
            new { journal = new { type, version, field, operation } };
        var median = Journal("matrix_volume", 2, "amount", "median");
        var total = Journal("matrix_volume", 2, "amount", "sum");
        var confirmed = Journal("water", 1, "ml", "confirmed-sum");
        var sleep = new { recovery = "sleep" };

        async Task<JsonElement> Pair(object x, int lag = 0)
        {
            using var response = await api.PostAsJsonAsync(PairPath, new { x, y = sleep, end = End, days = Days, lag });
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        static (string? Day, double? Value)[] Values(JsonElement report) => report.Child("points")
            .EnumerateArray().Select(p => (p.String("xDay"), p.Number("x"))).ToArray();

        var medians = await Pair(median);
        if (medians.Child("summary").String("method") != "spearman-series-journal-calendar-v1"
            || medians.Child("summary").Number("rho") != 1
            || !Values(medians).SequenceEqual([("2016-10-28", 0), ("2016-10-29", 10), ("2016-10-30", 16),
                ("2016-11-01", 40), ("2016-11-02", 50)]))
            throw new Exception("Daily journal medians must combine compatible versions, honor local days and keep a reported zero.");

        if (!Values(await Pair(total)).SequenceEqual([("2016-10-28", 0), ("2016-10-30", 32), ("2016-11-02", 50)])
            || !Values(await Pair(confirmed)).SequenceEqual([("2016-10-28", 0), ("2016-10-30", 375), ("2016-11-01", 0)])
            || !Values(await Pair(Journal("matrix_rating", 1, "score", "median"))).SequenceEqual([("2016-10-30", 3)]))
            throw new Exception("Totals need complete compatible amounts, explicit zero days need a local confirmation, and changed rating ranges must stay separate.");

        var shifted = await Pair(confirmed, 1);
        if (shifted.Child("points")[1].String("yDay") != "2016-10-31" || shifted.Child("points")[1].Number("y") != 336)
            throw new Exception("A journal lag must pair the next local date after the clock change.");

        using var matrix = await api.PostAsJsonAsync(MatrixPath, new { axes = new object[] { median, sleep, confirmed }, end = End, days = Days, lag = 0 });
        matrix.EnsureSuccessStatusCode();
        var cells = (await matrix.Content.ReadFromJsonAsync<JsonElement>()).Child("cells");
        if (cells.GetArrayLength() != 9 || cells[1].Number("n") != 5 || cells[1].Number("rho") != 1
            || cells[2].Number("n") != 3 || cells[2].Child("rho").ValueKind != JsonValueKind.Null)
            throw new Exception("The mixed matrix must use the same journal series as the pair view.");

        await sql.ExecuteAsync("""
            UPDATE entries SET values_json='{"amount":24}',version=version+1
            WHERE type='matrix_volume' AND observed_at=timestamptz '2016-10-30T01:30Z'
            """);
        if (Values(await Pair(median))[2].Value != 18 || Values(await Pair(total))[1].Value != 36)
            throw new Exception("A correction must feed both daily aggregations.");

        foreach (var invalid in new object[] {
            Journal("matrix_volume", 99, "amount", "median"),
            Journal("matrix_volume", 2, "amount", "confirmed-sum"),
            Journal("matrix_rating", 1, "score", "sum"),
            new { recovery = "sleep", journal = new { type = "water", version = 1, field = "ml", operation = "sum" } }
        })
        {
            using var rejected = await api.PostAsJsonAsync(PairPath, new { x = invalid, y = sleep, end = End, days = Days, lag = 0 });
            if (rejected.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Invalid journal definitions and mixed axis selectors must be rejected.");
        }
        await sql.ExecuteAsync("""
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            SELECT gen_random_uuid(),'matrix_volume',1,timestamptz '2016-10-22T12:00Z' + (i-1)*interval '1 day',now(),
                'Europe/Amsterdam',jsonb_build_object('amount',i),'fixture' FROM generate_series(1,5) i
            """);
        const string periodPath = "analyses/periods?from=2016-10-28&to=2016-11-02&referenceFrom=2016-10-22&referenceTo=2016-10-26";
        const string journalSelection = "&journalType=matrix_volume&journalVersion=2&journalField=amount&journalOperation=median";
        var periods = await api.GetFromJsonAsync<JsonElement>(periodPath + journalSelection);
        var selected = periods.Child("selected").Child("metrics")[0];
        if (periods.String("method") != "period-journal-daily-v1" || selected.Number("median") != 18
            || selected.Number("n") != 5 || selected.Number("missing") != 1 || selected.String("unit") != "ml"
            || periods.Child("reference").Child("metrics")[0].Number("median") != 3
            || periods.Child("differences")[0].Number("medianChange") != 15)
            throw new Exception("Journal periods compare day estimates in their original unit with coverage and corrected values.");
        var sparse = await api.GetFromJsonAsync<JsonElement>(periodPath + "&journalType=water&journalVersion=1&journalField=ml&journalOperation=confirmed-sum");
        if (sparse.Child("selected").Child("metrics")[0].Number("n") != 3
            || sparse.Child("differences")[0].Child("medianChange").ValueKind != JsonValueKind.Null)
            throw new Exception("A sparse period counts confirmed zeros and suppresses the estimated difference.");
        var recovery = await api.GetFromJsonAsync<JsonElement>(periodPath + "&recoveryMetric=hrv");
        if (recovery.Child("selected").Child("metrics").GetArrayLength() != 1 || recovery.Child("selected").Child("metrics")[0].String("key") != "hrv")
            throw new Exception("A recovery question can limit the result to one metric.");
        foreach (var invalid in new[] { "&journalType=water", journalSelection + "&recoveryMetric=sleep", journalSelection.Replace("journalVersion=2", "journalVersion=99") })
        {
            using var refused = await api.GetAsync(periodPath + invalid);
            if (refused.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("A period comparison must validate complete and exclusive axis selection.");
        }
        await sql.ExecuteAsync("""
            UPDATE entries SET values_json=jsonb_build_object('amount',1e308::numeric)
            WHERE type='matrix_volume' AND type_version IN (1,2) AND NOT deleted AND values_json ? 'amount'
            """);
        var extreme = await api.GetFromJsonAsync<JsonElement>(periodPath + journalSelection);
        if (extreme.Child("selected").Child("metrics")[0].Number("median") != 1e308
            || extreme.Child("reference").Child("metrics")[0].Number("mean") != 1e308
            || extreme.Child("differences")[0].Number("medianChange") != 0)
            throw new Exception("Finite journal readings must retain finite period aggregates even if intermediate sums overflow.");
        Console.WriteLine("OK journal matrix and pairs, version compatibility, local day weighting, corrections and confirmed beverage zeros");
        Console.WriteLine("OK journal period differences, original units, daily coverage, recovery scope and invalid selectors");
    }
}
