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
}
