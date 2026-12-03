using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Dapper;
using Life;
using Npgsql;

static class ExperimentChecks
{
    internal static async Task<Guid> CheckSeries(HttpClient api, NpgsqlConnection sql, Guid source, Guid other)
    {
        var first = new DateOnly(2012, 10, 22);
        await sql.ExecuteAsync("""
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT s.source,s.dataset,@first::date+i,'fixture.study',(@first::date+i)::timestamp AT TIME ZONE 'Europe/Amsterdam'
                + s.hour*interval '1 hour',s.v,s.unit
            FROM generate_series(0,13) i CROSS JOIN LATERAL (VALUES
                (@source,'history',1,CASE WHEN i<7 THEN 0 ELSE 8 END,''),
                (@source,'history',2,CASE WHEN i<7 THEN 0 ELSE 12 END,''),
                (@source,'history',3,90,'other'),(@source,'hourly',4,80,''),(@other,'history',5,70,'')
            ) s(source,dataset,hour,v,unit);
            UPDATE points SET value=NULL,state='unknown' WHERE source_id=@source AND dataset='history'
                AND metric='fixture.study' AND unit='' AND day=@first::date+4;
            INSERT INTO excluded_days VALUES(@source,@first::date+7);
            INSERT INTO points(source_id,dataset,day,metric,observed_at,state,unit)
            VALUES(@source,'history',@first,'fixture.study-state',@first::timestamp AT TIME ZONE 'UTC','unknown','');
            """, new { first, source, other });
        var series = new StudySeries(source, "history", "fixture.study", "");
        var choices = await api.GetFromJsonAsync<JsonElement>("series?numericOnly=true");
        if (choices.EnumerateArray().Any(s => s.GetProperty("metric").GetString() == "fixture.study-state")
            || !choices.EnumerateArray().Any(s => s.GetProperty("metric").GetString() == series.Metric))
            throw new Exception("The study picker must offer finite numeric series and omit categorical-only outcomes.");
        var protocol = new ExperimentInput("Synthetic series comparison", first, first.AddDays(7), first.AddDays(13),
            Outcome: "series", Series: series);
        using var created = await api.PostAsJsonAsync("experiments", protocol);
        created.EnsureSuccessStatusCode();
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await VerifySeries(api, id);
        var path = $"experiments/{id}/protocol?version=1";
        foreach (var invalid in new[] { protocol with { Series = null }, protocol with { Outcome = "rest" },
            protocol with { Series = series with { Unit = "unknown" } } })
            if ((await api.PutAsJsonAsync(path, invalid with { Reason = "Fixture amendment" })).StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Unavailable or mixed experiment outcome selectors must fail atomically.");
        (await api.PutAsJsonAsync(path, protocol with { Series = series with { Unit = "other" }, Reason = "Change selected unit" }))
            .EnsureSuccessStatusCode();
        var amended = await api.GetFromJsonAsync<JsonElement>($"experiments/{id}/report?version=2");
        if (amended.GetProperty("unit").GetString() != "other" || amended.GetProperty("difference").GetDouble() != 0)
            throw new Exception("A revised experiment must use exactly its new series.");
        await VerifySeries(api, id);
        return id;
    }

    internal static async Task VerifySeries(HttpClient api, Guid id)
    {
        var r = await api.GetFromJsonAsync<JsonElement>($"experiments/{id}/report?version=1");
        if (r.GetProperty("difference").GetDouble() != 10 || r.GetProperty("unit").GetString() != ""
            || r.GetProperty("baseline").GetProperty("available").GetInt32() != 6
            || r.GetProperty("intervention").GetProperty("missing").GetInt32() != 1
            || r.GetProperty("points")[0].GetProperty("value").GetDouble() != 0
            || r.GetProperty("points")[4].GetProperty("value").ValueKind != JsonValueKind.Null
            || r.GetProperty("points")[7].GetProperty("value").ValueKind != JsonValueKind.Null
            || r.GetProperty("points")[8].GetProperty("value").GetDouble() != 10
            || r.GetProperty("definition").GetProperty("series").GetProperty("dataset").GetString() != "history")
            throw new Exception("A versioned study must retain daily medians, units, gaps and a single source across restore.");
    }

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
