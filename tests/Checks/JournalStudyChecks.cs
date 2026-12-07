using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Life;
using Npgsql;

static class JournalStudyChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql)
    {
        var first = new DateOnly(2007, 10, 28);
        const string zone = "Europe/Amsterdam";
        const string marker = "journal-study-fixture";
        async Task<Guid> Entry(string type, int version, string at, object values, string entryZone = zone, bool deleted = false)
        {
            return await sql.ExecuteScalarAsync<Guid>("""
                INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash,deleted)
                VALUES(gen_random_uuid(),@type,@version,@at::timestamptz,now(),@entryZone,@json::jsonb,@marker,@deleted)
                RETURNING id
                """, new { type, version, at, entryZone, json = JsonSerializer.Serialize(values), marker, deleted });
        }
        string Time(int offset) => first.AddDays(offset).ToString("yyyy-MM-dd") + "T12:00:00Z";
        async Task Free(int offset, string entryZone = zone)
        {
            await Entry("journal.headache_free", 1, Time(offset), new { day = first.AddDays(offset).ToString("yyyy-MM-dd") }, entryZone);
        }
        await Entry("energy", 1, "2007-10-28T02:30:00+02:00", new { score = 1 });
        await Entry("energy", 2, "2007-10-28T02:30:00+01:00", new { score = 5, end = Time(1) });
        await Entry("energy", 1, Time(1), new { score = "invalid" });
        await Entry("energy", 1, Time(1), new { score = 6 });
        await Entry("energy", 1, Time(1), new { score = 1 }, deleted: true);
        await Entry("mood", 1, Time(1), new { score = 5 });
        for (int day = 2; day < 14; day++)
            await Entry("energy", 2, Time(day), new { score = day < 7 ? 3 : 4 });

        var protocol = new ExperimentInput("Synthetic journal study", first, first.AddDays(7), first.AddDays(13), Outcome: "energy");
        using var created = await api.PostAsJsonAsync("experiments", protocol);
        created.EnsureSuccessStatusCode();
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var path = $"experiments/{id}";
        async Task<JsonElement> Report(int version) =>
            await api.GetFromJsonAsync<JsonElement>(path + "/report?version=" + version);
        var ratings = await Report(1);
        if (ratings.GetProperty("points").GetArrayLength() != 14 || ratings.GetProperty("points")[0].GetProperty("value").GetDouble() != 3
            || ratings.GetProperty("points")[1].GetProperty("value").ValueKind != JsonValueKind.Null
            || ratings.GetProperty("baseline").GetProperty("available").GetInt32() != 6
            || ratings.GetProperty("difference").GetDouble() != 1 || ratings.GetProperty("differenceUnit").GetString() != "score")
            throw new Exception("Daily journal medians must combine valid score versions on the observation day and retain missing days.");

        await Entry("headache", 1, Time(-1), new { end = "2007-10-29T00:00:00+01:00" });
        await Entry("headache", 1, Time(0), new { });
        var conflict = await Entry("headache", 1, Time(2), new { });
        await Free(2);
        await Free(1, "UTC");
        for (int day = 3; day < 14; day++) await Free(day);
        (await api.PutAsJsonAsync(path + "/protocol?version=1", protocol with { Outcome = "headache-days", Reason = "Assess headache days" }))
            .EnsureSuccessStatusCode();
        var headaches = await Report(2);
        var points = headaches.GetProperty("points");
        if (points[0].GetProperty("value").GetDouble() != 100 || points[1].GetProperty("value").ValueKind != JsonValueKind.Null
            || points[1].GetProperty("conflicting").GetBoolean() || !points[2].GetProperty("conflicting").GetBoolean()
            || points[2].GetProperty("value").ValueKind != JsonValueKind.Null || points[3].GetProperty("value").GetDouble() != 0
            || headaches.GetProperty("difference").GetDouble() != -20 || headaches.GetProperty("unit").GetString() != "%"
            || headaches.GetProperty("differenceUnit").GetString() != "percentage-points")
            throw new Exception("Headache comparisons must count distinct evidenced days, retaining conflicts and gaps across midnight.");
        await sql.ExecuteAsync("UPDATE entries SET deleted=true WHERE id=@conflict", new { conflict });
        if ((await Report(2)).GetProperty("points")[2].GetProperty("value").GetDouble() != 0
            || (await Report(1)).GetProperty("difference").GetDouble() != 1)
            throw new Exception("A corrected diary must update the affected outcome while preserving the previous protocol choice.");
        (await api.DeleteAsync(path)).EnsureSuccessStatusCode();
        await sql.ExecuteAsync("DELETE FROM entries WHERE original_hash=@marker", new { marker });
    }

    internal static async Task<Guid> RunCustomFields(HttpClient api, NpgsqlConnection sql)
    {
        const string type = "study_recovery_volume";
        var first = new DateOnly(2017, 10, 29);
        await sql.ExecuteAsync("""
            INSERT INTO entry_types(key,version,label,fields)
            SELECT @type,v,'Fixture recovery',jsonb_build_array(
                jsonb_build_object('key','amount','label','Volume','kind','number','unit',CASE WHEN v=3 THEN 'L' ELSE 'ml' END),
                jsonb_build_object('key','notes','label','Notes','kind','text'))
            FROM generate_series(1,3) v;
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            SELECT gen_random_uuid(),@type,v,at::timestamptz,now(),'Europe/Amsterdam',jsonb_build_object('amount',amount),'study-fixture'
            FROM (VALUES (1,'2017-10-29T02:30:00+02:00',10),(2,'2017-10-29T02:30:00+01:00',30),
                (3,'2017-10-30T12:00Z',1),(2,'2017-10-30T13:00Z',40),(2,'2017-11-01T12:00Z',0)) x(v,at,amount);
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash)
            VALUES(gen_random_uuid(),'complete',1,'2017-10-29T12:00Z',now(),'Europe/Amsterdam','{"day":"2017-10-29"}','study-fixture');
            """, new { type });
        var field = new JournalCorrelationAxis(type, 1, "amount", "median");
        var total = new StudyOutcome("journal", Journal: field with { Operation = "sum" });
        var confirmed = new StudyOutcome("journal", Journal: new("water", 1, "ml", "confirmed-sum"));
        var input = new ExperimentInput("Synthetic versioned field", first, first.AddDays(3), first.AddDays(5),
            Outcome: "journal", SecondaryOutcomes: [total, confirmed], Journal: field);
        foreach (var invalid in new[]
        {
            input with { Journal = null }, input with { Outcome = "energy" },
            input with { Journal = field with { Version = 99 } }, input with { Journal = field with { Field = "notes" } },
            input with { Journal = field with { Operation = "confirmed-sum" } },
            input with { SecondaryOutcomes = [new("journal", Journal: field)] },
        })
        {
            using var rejected = await api.PostAsJsonAsync("experiments", invalid);
            if (rejected.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("A study must reject invalid or duplicate numeric journal field selections.");
        }
        using var created = await api.PostAsJsonAsync("experiments", input);
        created.EnsureSuccessStatusCode();
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await VerifyCustomFields(api, id, firstMedian: 20, firstTotal: 40);
        await sql.ExecuteAsync("""
            UPDATE entries SET values_json='{"amount":50}',version=version+1
            WHERE type=@type AND observed_at=timestamptz '2017-10-29T02:30:00+01:00'
            """, new { type });
        await VerifyCustomFields(api, id);
        return id;
    }

    internal static async Task VerifyCustomFields(HttpClient api, Guid id, double firstMedian = 30, double firstTotal = 60)
    {
        var path = $"experiments/{id}/report?version=1";
        var median = await api.GetFromJsonAsync<JsonElement>(path);
        var total = await api.GetFromJsonAsync<JsonElement>(path + "&secondary=1");
        var confirmed = await api.GetFromJsonAsync<JsonElement>(path + "&secondary=2");
        static double?[] Values(JsonElement report) => report.GetProperty("points").EnumerateArray()
            .Select(point => point.Number("value")).ToArray();
        if (!Values(median).SequenceEqual([firstMedian, 40, null, 0, null, null])
            || !Values(total).SequenceEqual([firstTotal, null, null, 0, null, null])
            || !Values(confirmed).SequenceEqual([0, null, null, null, null, null])
            || median.String("unit") != "ml" || median.String("method") != Experiments.JournalFieldMethods["median"]
            || total.String("method") != Experiments.JournalFieldMethods["sum"]
            || confirmed.String("method") != Experiments.JournalFieldMethods["confirmed-sum"]
            || median.Child("definition").Child("journal").Number("version") != 1)
            throw new Exception("A study must retain the selected field version, local days, valid zeros and missing values across corrections and restore.");
        Console.WriteLine("OK versioned custom study field, daily aggregations, correction and archive compatibility");
    }
}
