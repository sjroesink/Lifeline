using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Npgsql;

static class FoodHeadacheChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql)
    {
        await sql.ExecuteAsync(
            """
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            SELECT gen_random_uuid(),type,1,(day + time '12:00') AT TIME ZONE 'Europe/Amsterdam',now(),'Europe/Amsterdam',
                jsonb_build_object('day',to_char(day,'YYYY-MM-DD')),'fixture'
            FROM (SELECT date '2015-03-15'+i AS day FROM generate_series(0,12) i) d
            CROSS JOIN (VALUES ('journal.food_complete'),('journal.headache_free')) t(type)
            WHERE type='journal.food_complete' OR day BETWEEN '2015-03-16' AND '2015-03-20';
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            SELECT gen_random_uuid(),type,1,(date '2015-03-23'+i+at) AT TIME ZONE 'Europe/Amsterdam',now(),'Europe/Amsterdam',payload,'fixture'
            FROM generate_series(0,4) i CROSS JOIN (VALUES
                ('headache',time '12:00','{"severity":"moderate"}'::jsonb),
                ('headache',time '12:30','{"severity":"mild"}'),
                ('meal',time '06:00','{"ingredients":[{"name":"Oats"},{"name":" oats "},{"name":"Milk"}]}'),
                ('meal',time '12:00','{"ingredients":[{"name":"Boundary"}]}')
            ) t(type,at,payload);
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            SELECT gen_random_uuid(),'meal',1,(date '2015-03-16'+i+time '11:00') AT TIME ZONE 'Europe/Amsterdam',now(),'Europe/Amsterdam',
                '{"ingredients":[{"name":"milk"}]}','fixture' FROM generate_series(0,2) i;
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            SELECT gen_random_uuid(),'meal',1,(date '2015-03-16'+i+time '11:20') AT TIME ZONE 'Europe/Amsterdam',
                now(),'Europe/Amsterdam','{"ingredients":[{"name":"Pear"},{"name":"pear"}]}','fixture'
            FROM unnest(ARRAY[0,2,7,8]) i;
            """
        );
        const string path = "analyses/food-headache?end=2015-03-27&days=5&hours=";
        var report = await api.GetFromJsonAsync<JsonElement>(path + "6");
        int Count(string key) => report.GetProperty(key).GetInt32();
        JsonElement Ingredient(string name) =>
            report
                .GetProperty("ingredients")
                .EnumerateArray()
                .Single(i =>
                    string.Equals(
                        i.GetProperty("name").GetString(),
                        name,
                        StringComparison.OrdinalIgnoreCase
                    )
                );
        if (
            Count("onsetDays") != 5
            || Count("eligible") != 5
            || Ingredient("oats").GetProperty("differencePoints").GetDouble() != 100
            || Ingredient("milk").GetProperty("differencePoints").GetDouble() != 40
            || report.GetProperty("ingredients").GetArrayLength() != 3
        )
            throw new Exception(
                "Match the first onset per day and count each ingredient once in the half-open window."
            );
        var pear = Ingredient("pear");
        if (pear.GetProperty("both").GetInt32() != 1 || pear.GetProperty("onsetOnly").GetInt32() != 1
            || pear.GetProperty("controlOnly").GetInt32() != 1 || pear.GetProperty("neither").GetInt32() != 2
            || pear.GetProperty("differencePoints").GetDouble() != 0)
            throw new Exception("Retain paired exposures even when the marginal frequencies are equal.");
        report = await api.GetFromJsonAsync<JsonElement>(path + "24");
        if (Ingredient("boundary").GetProperty("onset").GetInt32() != 4)
            throw new Exception("The previous day's noon meal belongs to the 24-hour window.");
        await sql.ExecuteAsync("""
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            SELECT gen_random_uuid(),'symptom',1,(date '2015-03-23'+i+time '12:00') AT TIME ZONE 'Europe/Amsterdam',
                now(),'Europe/Amsterdam',jsonb_build_object('name',' Fixture cramps ','severity',3),'fixture' FROM generate_series(0,4) i;
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            SELECT gen_random_uuid(),'journal.symptom_free',1,now(),now(),'Europe/Amsterdam',
                jsonb_build_object('name',CASE WHEN i=1 THEN 'Different symptom' ELSE 'fixture CRAMPS' END,
                    'day',to_char(date '2015-03-16'+i,'YYYY-MM-DD')),'fixture' FROM unnest(ARRAY[0,1,2,3,4,11]) AS i;
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash) VALUES
              (gen_random_uuid(),'symptom',1,'2015-03-15T23:30+01',now(),'Europe/Amsterdam',
                '{"name":"Fixture cramps","severity":3,"end":"2015-03-16T00:01+01:00"}','fixture'),
              (gen_random_uuid(),'symptom',1,'2015-03-18T07:00+01',now(),'Europe/Amsterdam',
                '{"name":"Other","severity":3}','fixture');
            """);
        var options = await api.GetFromJsonAsync<string[]>("analyses/food-symptom/names?end=2015-03-27&days=5");
        if (options is not ["Fixture cramps"])
            throw new Exception("Offer symptom names from the selected onset dates only.");
        async Task<HttpResponseMessage> Named(string symptom) => await api.PostAsJsonAsync("analyses/food-symptom",
            new { end = "2015-03-27", days = 5, hours = 6, symptom });
        using var matched = await Named("  FIXTURE cramps  ");
        matched.EnsureSuccessStatusCode();
        report = await matched.Content.ReadFromJsonAsync<JsonElement>();
        if (Count("onsetDays") != 5 || Count("conflicting") != 2 || Count("missingControl") != 1
            || Count("eligible") != 2 || Ingredient("oats").GetProperty("onset").GetInt32() != 2)
            throw new Exception("Match named onsets, overnight intervals and explicit absences for that symptom alone.");
        using var blank = await Named(" ");
        if (blank.StatusCode != HttpStatusCode.BadRequest) throw new Exception("A named symptom is required.");
        await sql.ExecuteAsync(
            """
            UPDATE entries SET deleted=true WHERE type='journal.food_complete' AND values_json->>'day'='2015-03-23';
            UPDATE entries SET deleted=true WHERE type='journal.headache_free' AND values_json->>'day'='2015-03-17';
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash) VALUES
              (gen_random_uuid(),'meal',1,'2015-03-23T09:00+01',now(),'Europe/Amsterdam','{}','fixture'),
              (gen_random_uuid(),'headache',1,'2015-03-17T23:00+01',now(),'Europe/Amsterdam','{"end":"2015-03-18T00:01"}','fixture'),
              (gen_random_uuid(),'headache',1,'2015-04-05T02:30+02',now(),'Europe/Amsterdam','{}','fixture'),
              (gen_random_uuid(),'journal.headache_free',1,now(),now(),'Europe/Amsterdam','{"day":"2015-03-29"}','fixture');
            """
        );
        report = await api.GetFromJsonAsync<JsonElement>(path + "6");
        if (
            Count("missingDiary") != 1
            || Count("unknownMeals") != 1
            || Count("conflicting") != 2
            || Count("eligible") != 2
            || Ingredient("milk").GetProperty("differencePoints").ValueKind != JsonValueKind.Null
        )
            throw new Exception(
                "Keep overlapping coverage problems visible and exclude conflicting controls and small-sample differences."
            );
        await sql.ExecuteAsync(
            "UPDATE entries SET deleted=true WHERE type='headache' AND observed_at='2015-03-17T23:00+01'::timestamptz"
        );
        report = await api.GetFromJsonAsync<JsonElement>(path + "6");
        if (Count("missingControl") != 1 || Count("eligible") != 3)
            throw new Exception(
                "Recompute corrected episodes and require an explicit headache-free control day."
            );
        report = await api.GetFromJsonAsync<JsonElement>(
            "analyses/food-headache?end=2015-04-05&days=1&hours=24"
        );
        if (
            Count("clock") != 1
            || Count("eligible") != 0
            || (await api.GetAsync(path + "12")).StatusCode != HttpStatusCode.BadRequest
        )
            throw new Exception(
                "Reject unsupported lookbacks and skip the missing local control hour at the spring clock change."
            );
        Console.WriteLine(
            "OK food and headache windows, matched control days, completeness, corrections, DST and small samples"
        );
    }
}
