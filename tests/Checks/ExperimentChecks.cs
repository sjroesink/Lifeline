using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Life;
using Npgsql;

static class ExperimentChecks
{
    internal static async Task<Guid> Run(HttpClient api, NpgsqlConnection sql, Guid source)
    {
        var first = new DateOnly(2024, 1, 1);
        var definition = new ExperimentInput(
            "Synthetic crossover",
            first,
            first.AddDays(28),
            first.AddDays(55),
            "rest",
            "Usual versus changed routine",
            "Each morning"
        );
        var create = await api.PostAsJsonAsync("experiments", definition);
        create.EnsureSuccessStatusCode();
        var id = (await create.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id")
            .GetGuid();
        var path = "experiments/" + id;
        await sql.ExecuteAsync(
            """
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT @source,'heart',CAST(@first AS date)+n,'heart.rest',(CAST(@first AS date)+n)::timestamp AT TIME ZONE 'UTC',
              CASE WHEN n<28 THEN 50 ELSE 60 END,'bpm' FROM generate_series(0,55) n
            """,
            new { source, first }
        );
        async Task<JsonElement> Report(int version) =>
            await api.GetFromJsonAsync<JsonElement>(path + "/report?version=" + version);
        var report = await Report(1);
        void Check(bool success, string label)
        {
            if (!success)
                throw new Exception(label);
            Console.WriteLine("OK " + label);
        }
        Check(
            report.GetProperty("difference").GetDouble() == 10
                && report.GetProperty("uncertainty").EnumerateArray().All(v => v.GetDouble() == 10),
            "known before/after effect and moving-block interval use original units"
        );
        var day = first.AddDays(28);
        var checkin = new ExperimentDay(1, "missed", true, false, "Synthetic note");
        (
            await api.PutAsJsonAsync(path + "/days/" + day.ToString("yyyy-MM-dd"), checkin)
        ).EnsureSuccessStatusCode();
        Check(
            (
                await api.PutAsJsonAsync(path + "/days/" + day.ToString("yyyy-MM-dd"), checkin)
            ).StatusCode == HttpStatusCode.Conflict,
            "concurrent daily experiment edits require the current revision"
        );
        report = await Report(1);
        Check(
            report
                .GetProperty("sensitivity")
                .GetProperty("intervention")
                .GetProperty("available")
                .GetInt32() == 27,
            "sensitivity analysis excludes marked illness and missed adherence once"
        );
        var amended = definition with
        {
            Repeats = 2,
            WashoutDays = 1,
            Randomize = true,
            Reason = "Test counterbalanced pairs",
        };
        (await api.PutAsJsonAsync(path + "/protocol?version=1", amended)).EnsureSuccessStatusCode();
        Check(
            (await api.PutAsJsonAsync(path + "/protocol?version=1", amended)).StatusCode
                == HttpStatusCode.Conflict,
            "stale protocol amendment rejected"
        );
        var latest = await Report(2);
        var phases = latest
            .GetProperty("phases")
            .EnumerateArray()
            .Select(p => p.GetProperty("arm").GetString())
            .ToArray();
        Check(
            phases.Length == 4
                && phases.Chunk(2).All(pair => pair.Distinct().Count() == 2)
                && latest.GetProperty("baseline").GetProperty("washout").GetInt32()
                    + latest.GetProperty("intervention").GetProperty("washout").GetInt32()
                    > 0,
            "randomized AB/BA cycles retain the frozen plan and washout"
        );
        Check(
            latest.GetProperty("uncertainty").ValueKind == JsonValueKind.Null
                && (await Report(1)).GetProperty("baseline").GetProperty("available").GetInt32()
                    == 28,
            "missing outcomes suppress interval and earlier protocol remains readable"
        );
        return id;
    }
}
