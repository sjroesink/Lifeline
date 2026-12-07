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
        var illness = new
        {
            id = Guid.NewGuid(), type = "journal.illness", typeVersion = 1,
            observedAt = "2024-01-29T15:00:00Z", recordedAt = "2024-02-01T10:00:00Z",
            zone = "America/New_York", values = new { last_day = "2024-01-30" }
        };
        (await api.PostAsJsonAsync("entries", illness)).EnsureSuccessStatusCode();
        (await api.PostAsJsonAsync("entries", illness with
        {
            id = Guid.NewGuid(), type = "journal.vacation", zone = "Europe/Amsterdam",
            observedAt = "2024-01-31T12:00:00Z", values = new { last_day = "2024-02-02" }
        })).EnsureSuccessStatusCode();
        var reportWithPeriods = path + "/report?version=1&includeJournalPeriods=true";
        report = await api.GetFromJsonAsync<JsonElement>(reportWithPeriods);
        var sensitivity = report.GetProperty("journalSensitivity");
        var journalDays = sensitivity.GetProperty("days");
        Check(
            (await Report(1)).GetProperty("journalSensitivity").ValueKind == JsonValueKind.Null
                && report.GetProperty("intervention").GetProperty("available").GetInt32() == 28
                && report.GetProperty("sensitivity").GetProperty("intervention").GetProperty("available").GetInt32() == 27
                && sensitivity.GetProperty("intervention").GetProperty("available").GetInt32() == 23
                && journalDays.EnumerateObject().Count() == 5
                && journalDays.GetProperty("2024-01-31").GetProperty("illness").GetBoolean()
                && journalDays.GetProperty("2024-01-31").GetProperty("vacation").GetBoolean(),
            "owner opt-in projects inclusive journal intervals into the report zone and excludes overlaps once"
        );
        using (var correction = new HttpRequestMessage(HttpMethod.Patch, "entries/" + illness.id))
        {
            correction.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
            correction.Content = JsonContent.Create(illness with { values = new { last_day = "2024-01-29" } });
            (await api.SendAsync(correction)).EnsureSuccessStatusCode();
        }
        report = await api.GetFromJsonAsync<JsonElement>(reportWithPeriods);
        var revisedDay = report.GetProperty("journalSensitivity").GetProperty("days").GetProperty("2024-01-31");
        Check(!revisedDay.GetProperty("illness").GetBoolean() && revisedDay.GetProperty("vacation").GetBoolean(),
            "correcting an illness period updates the historical exclusion without erasing a concurrent vacation");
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

    internal static async Task CheckCycles(HttpClient api, NpgsqlConnection sql, Guid source)
    {
        var first = new DateOnly(2014, 6, 1);
        const string metric = "fixture.cycle";
        await sql.ExecuteAsync("""
            INSERT INTO points(source_id,dataset,day,metric,observed_at,value,unit)
            SELECT @source,'history',@first::date+i,@metric,(@first::date+i)::timestamp AT TIME ZONE 'Europe/Amsterdam',
                CASE WHEN i<8 THEN 0 WHEN i=8 THEN 999 WHEN i<16 THEN 2 WHEN i<24 THEN 104
                    WHEN i=24 THEN -999 WHEN i<32 THEN 100 WHEN i<40 THEN 10 ELSE 11 END,'fixture-unit'
            FROM generate_series(0,47) i WHERE i<=4 OR i BETWEEN 8 AND 20 OR i BETWEEN 24 AND 35 OR i>=40;
            """, new { source, first, metric });
        var input = new ExperimentInput("Synthetic cycle contrasts", first, first.AddDays(8), first.AddDays(15),
            Outcome: "series", Repeats: 3, WashoutDays: 1, Randomize: true, Series: new(source, "history", metric, "fixture-unit"));
        using var created = await api.PostAsJsonAsync("experiments", input);
        created.EnsureSuccessStatusCode();
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var path = $"experiments/{id}";
        var phases = new[] { "A", "B", "B", "A", "A", "B" }.Select((arm, index) =>
            new ExperimentPhase(arm, first.AddDays(index * 8), first.AddDays(index * 8 + 7))).ToArray();
        // Use a reproducible draw with both orders while keeping the production randomization independent.
        await sql.ExecuteAsync("UPDATE experiment_protocols SET phases=CAST(@phases AS jsonb) WHERE experiment_id=@id AND version=1",
            new { id, phases = JsonSerializer.Serialize(phases, Database.Json) });
        var checkInDay = first.AddDays(4);
        (await api.PutAsJsonAsync($"{path}/days/{checkInDay:yyyy-MM-dd}", new ExperimentDay(1, "missed", true, false, "")))
            .EnsureSuccessStatusCode();
        (await api.PostAsJsonAsync("entries", new
        {
            id = Guid.NewGuid(), type = "journal.illness", typeVersion = 1,
            observedAt = "2014-06-17T15:00:00Z", recordedAt = "2014-06-18T10:00:00Z",
            zone = "Europe/Amsterdam", values = new { last_day = "2014-06-17" }
        })).EnsureSuccessStatusCode();
        var report = await api.GetFromJsonAsync<JsonElement>(path + "/report?version=1&includeJournalPeriods=true");
        var comparison = report.GetProperty("cycleComparison").Deserialize<StudyCycleReport>(Database.Json)!;
        if (report.GetProperty("difference").GetDouble() >= 0 || report.GetProperty("uncertainty").ValueKind != JsonValueKind.Null
            || comparison.All != new StudyCycleSummary(2, 3, 2, 4)
            || comparison.CheckIns != new StudyCycleSummary(1, null, null, null)
            || comparison.Journal != new StudyCycleSummary(0, null, null, null)
            || comparison.Cycles[0].All is not { Baseline.Available: 5, Intervention.Available: 7, Intervention.Washout: 1, Difference: 2 }
            || comparison.Cycles[1] is not { First.Arm: "B", All.Difference: 4, All.Baseline.Mean: 100, All.Intervention.Washout: 0 }
            || comparison.Cycles[2].All is not { Baseline.Available: 4, Difference: null })
            throw new Exception("Repeated experiments must compare A and B within their frozen cycle, skipping washout and applying the selected exclusions.");
        var withoutOptIn = await api.GetFromJsonAsync<JsonElement>(path + "/report?version=1");
        if (withoutOptIn.GetProperty("cycleComparison").GetProperty("journal").ValueKind != JsonValueKind.Null)
            throw new Exception("Only the owner report with journal analysis enabled may include diary-filtered results.");
        var points = report.GetProperty("points").Deserialize<StudyPoint[]>(Database.Json)!;
        var snapshot = StudyStatistics.CompareCycles(phases, points, phases[3].End, _ => true, null)!;
        if (snapshot.Cycles[1] is not { Status: "ongoing", All.Difference: null } || snapshot.Cycles[2].Status != "scheduled"
            || snapshot.All != new StudyCycleSummary(1, null, null, null))
            throw new Exception("An ongoing cycle may show coverage and may contribute only after its final day.");
        Console.WriteLine("OK equal cycle weights, reversed order, washout, missing measurements, diary filters and unfinished schedules");
    }

    internal static async Task<(Guid Id, string Phases)> CheckSecondaryOutcomes(HttpClient api, Guid source)
    {
        var first = new DateOnly(2012, 10, 22);
        var series = new StudyOutcome("series", new(source, "history", "fixture.study", "other"));
        var headache = new StudyOutcome("headache-days");
        var input = new ExperimentInput("Synthetic multiple outcomes", first, first.AddDays(7), first.AddDays(13),
            Outcome: "energy", Repeats: 8, WashoutDays: 1, Randomize: true, SecondaryOutcomes: [series, headache]);
        foreach (var selection in new StudyOutcome[][]
        {
            [new("energy")], [series, series], [series with { Series = series.Series! with { Unit = "unavailable" } }],
            [new("sleep"), new("rest"), new("hrv"), new("score")],
        })
        {
            using var invalid = await api.PostAsJsonAsync("experiments", input with { SecondaryOutcomes = selection });
            if (invalid.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Repeated, unavailable and excessive outcome selections must fail atomically.");
        }
        foreach (var (type, values) in new (string, object)[]
        {
            ("energy", new { score = 3 }), ("journal.headache_free", new { day = first }),
        })
            (await api.PostAsJsonAsync("entries", new
            {
                id = Guid.NewGuid(), type, typeVersion = 1, observedAt = "2012-10-22T13:00:00Z",
                recordedAt = "2012-10-22T13:00:00Z", zone = "Europe/Amsterdam", values,
            })).EnsureSuccessStatusCode();
        using var created = await api.PostAsJsonAsync("experiments", input);
        created.EnsureSuccessStatusCode();
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var primary = await api.GetFromJsonAsync<JsonElement>($"experiments/{id}/report?version=1");
        var phases = primary.GetProperty("phases").GetRawText();
        (await api.PutAsJsonAsync($"experiments/{id}/protocol?version=1", input with
        {
            Reason = "Report headache before the source series", SecondaryOutcomes = [headache, series],
        })).EnsureSuccessStatusCode();
        await VerifySecondaryOutcomes(api, id, phases);
        return (id, phases);
    }

    internal static async Task VerifySecondaryOutcomes(HttpClient api, Guid id, string phases)
    {
        Task<JsonElement> Read(string query) => api.GetFromJsonAsync<JsonElement>($"experiments/{id}/report?version=" + query);
        var primary = await Read("2");
        var oldSeries = await Read("1&secondary=1");
        var currentSeries = await Read("2&secondary=2");
        var headache = await Read("2&secondary=1");
        if (primary.GetProperty("outcomeIndex").GetInt32() != 0 || primary.GetProperty("points")[0].GetProperty("value").GetInt32() != 3
            || primary.GetProperty("unit").GetString() != "score" || primary.GetProperty("phases").GetRawText() != phases
            || oldSeries.GetProperty("phases").GetRawText() != phases || oldSeries.GetProperty("outcomeIndex").GetInt32() != 1
            || oldSeries.GetProperty("unit").GetString() != "other" || oldSeries.GetProperty("points")[0].GetProperty("value").GetDouble() != 90
            || currentSeries.GetProperty("outcomeIndex").GetInt32() != 2 || currentSeries.GetProperty("unit").GetString() != "other"
            || currentSeries.GetProperty("points").GetRawText() != oldSeries.GetProperty("points").GetRawText()
            || headache.GetProperty("method").GetString() != Experiments.HeadacheMethod
            || headache.GetProperty("differenceUnit").GetString() != "percentage-points"
            || headache.GetProperty("points")[0].GetProperty("value").GetDouble() != 0
            || headache.GetProperty("definition").GetProperty("outcome").GetString() != "energy")
            throw new Exception("Secondary reports must retain their exact outcome, phase plan, daily values and units across protocol revisions and restore.");
        foreach (var invalid in new[] { -1, 0, 3 })
            if ((await api.GetAsync($"experiments/{id}/report?version=1&secondary={invalid}")).StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("A secondary selector must refer to an outcome in the requested protocol version.");
        Console.WriteLine("OK versioned exploratory outcomes, preserved randomized order, explicit selection and unit-specific results");
    }
}
