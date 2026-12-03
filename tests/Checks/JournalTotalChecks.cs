using System.Net;
using System.Net.Http.Json;
using Dapper;
using Life;
using Npgsql;

static class JournalTotalChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql, NpgsqlDataSource db)
    {
        await sql.ExecuteAsync("""
            INSERT INTO entry_types(key,version,label,fields)
            SELECT 'fixture_totals',v,'Fixture volume',jsonb_build_array(
                jsonb_build_object('key','amount','label',CASE WHEN v=4 THEN 'Remaining volume' ELSE 'Volume' END,
                    'kind','number','unit',CASE WHEN v=1 THEN 'L' ELSE 'ml' END),
                jsonb_build_object('key','kind','label',CASE WHEN v=4 THEN 'Container' ELSE 'Kind' END,
                    'kind','choice','options',jsonb_build_array('A','B')))
            FROM generate_series(1,4) v;
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash,deleted)
            SELECT gen_random_uuid(),'fixture_totals',v,at::timestamptz,now(),'America/New_York',payload::jsonb,'fixture',erased
            FROM (VALUES
                (1,'2015-10-25T00:30Z','{"amount":3,"kind":"A"}',false),
                (2,'2015-10-25T00:30Z','{"amount":0.1,"kind":"A"}',false),
                (3,'2015-10-25T01:30Z','{"amount":0.2,"kind":"A"}',false),
                (3,'2015-10-25T02:00Z','{"amount":0,"kind":"B"}',false),
                (3,'2015-10-25T02:01Z','{"kind":"A"}',false),
                (3,'2015-10-25T02:02Z','{"amount":4}',false),
                (4,'2015-10-25T02:02Z','{"amount":99,"kind":"A"}',false),
                (3,'2015-11-01T04:30Z','{"amount":2}',false),
                (3,'2015-11-01T05:30Z','{"amount":3}',false),
                (3,'2015-03-08T05:30Z','{"amount":4}',false),
                (3,'2015-10-25T02:03Z','{"amount":4,"kind":"A"}',true),
                (3,'2015-10-25T23:00Z','{"amount":4,"kind":"A"}',false)
            ) e(v,at,payload,erased);
            """);
        const string path = "entries/summary?type=fixture_totals&version=3&from=2015-10-25&to=2015-10-25";
        async Task<JournalTotal> Read(string suffix) => (await api.GetFromJsonAsync<JournalTotal>(path + suffix))!;
        if (await Read("") != new JournalTotal(7, 1, 0, null, 0)
            || await Read("&field=amount") != new JournalTotal(7, 1, 4, "4.3", 0)
            || await Read("&field=amount&choice=kind&value=A") != new JournalTotal(4, 1, 2, "0.3", 2)
            || await Read("&field=amount&choice=kind&value=B") != new JournalTotal(1, 1, 1, "0", 2)
            || await Read("&field=amount&fromClock=02:30&untilClock=03:00") != new JournalTotal(3, 1, 2, "0.3", 0)
            || await Read("&field=amount&fromClock=02:30&untilClock=03:00&strictStart=true") != new JournalTotal(0, 0, 0, null, 0))
            throw new Exception("Journal totals must distinguish entries, compatible quantities, exact zero and missing choices.");
        await sql.ExecuteAsync("UPDATE entries SET values_json=jsonb_set(values_json,'{amount}','2.2'),version=version+1 WHERE type='fixture_totals' AND values_json->>'amount'='0.2'");
        if ((await Read("&field=amount&choice=kind&value=A")).Total != "2.3")
            throw new Exception("Journal totals must reflect the current corrected quantity.");
        var havana = TimeZoneInfo.FindSystemTimeZoneById("America/Havana");
        foreach (var (day, expected) in new[] { (new DateOnly(2015, 11, 1), "5"), (new DateOnly(2015, 3, 8), "4") })
        {
            var result = await JournalTotals.Read("fixture_totals", 3, day, day, "amount", null, null,
                null, null, null, db, havana, CancellationToken.None);
            if (result.Total != expected)
                throw new Exception("Journal day boundaries must include both repeated midnights and support skipped midnight.");
        }
        foreach (var suffix in new[] { "&field=kind", "&choice=kind", "&choice=kind&value=C", "&untilClock=27:00" })
            if ((await api.GetAsync(path + suffix)).StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Unsupported journal summary selections must be rejected.");
        Console.WriteLine("OK exact journal totals across versions, repeated minutes, missing values, corrections and erasures");
    }
}
