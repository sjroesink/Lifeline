using System.Net;
using System.Net.Http.Json;
using Dapper;
using Life;
using Npgsql;

static class EventSearchChecks
{
    internal static async Task Run(HttpClient api, NpgsqlConnection sql)
    {
        await sql.ExecuteAsync("""
            INSERT INTO entry_types VALUES ('fixture_search',1,'Earlier fixture label','[]'),
                ('fixture_search',2,'Current fixture label','[]');
            INSERT INTO entries(id,type,type_version,observed_at,recorded_at,zone,values_json,original_hash,deleted)
            SELECT ('00000000-0000-4000-8000-' || lpad(i::text,12,'0'))::uuid,'fixture_search',
                CASE WHEN i=1 THEN 1 ELSE 2 END,
                CASE WHEN i=0 THEN timestamptz '2015-10-24T21:59:59.999999Z'
                     WHEN i=1 THEN timestamptz '2015-10-24T22:00Z'
                     WHEN i=7 THEN timestamptz '2015-10-25T23:00Z'
                     ELSE timestamptz '2015-10-25T01:15:00.000001Z' END,
                now(),'Europe/Amsterdam',
                CASE WHEN i=4 THEN '{"%_fixture":"key only"}'::jsonb
                     WHEN i=5 THEN jsonb_build_object('text',repeat('x',33000))
                     ELSE '{"ingredients":[{"name":"%_Fixture"}]}'::jsonb END,'fixture',i=6
            FROM generate_series(0,7) i;
            """);
        var day = new DateOnly(2015, 10, 25);
        var query = new EventSearch(day, day, "fixture_search", "%_fixture", PageSize: 1);
        var selection = new OccurrenceRequest("first", day, day, query.Type, query.Text);
        async Task<OccurrenceEntry?> Find(OccurrenceRequest request)
        {
            using var reply = await api.PostAsJsonAsync("entries/occurrence", request);
            reply.EnsureSuccessStatusCode();
            return (await reply.Content.ReadFromJsonAsync<OccurrenceResult>())!.Entry;
        }
        var earliest = await Find(selection);
        var latest = await Find(selection with { Direction = "last" });
        if (earliest?.Id.ToString()[^1] != '1' || earliest.Label != "Earlier fixture label"
            || latest?.Id.ToString()[^1] != '3'
            || (await Find(selection with { From = null, To = day.AddYears(8) }))?.Id.ToString()[^1] != '0'
            || (await Find(selection with { FromClock = "02:15", StrictStart = true }))?.Id.ToString()[^1] != '2'
            || await Find(selection with { FromClock = "02:16", UntilClock = "23:00" }) != null)
            throw new Exception("Occurrence lookup must honor recorded instants, date and clock limits, ties, erasure and historical labels.");
        foreach (var invalid in new[] { selection with { Direction = "nearest" }, selection with { Type = null, Text = " " },
            selection with { From = day.AddDays(1) }, selection with { StrictStart = true } })
            if ((await api.PostAsJsonAsync("entries/occurrence", invalid)).StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Invalid journal occurrence requests must be rejected.");
        async Task<EventPage> Read(EventSearch request)
        {
            using var response = await api.PostAsJsonAsync("entries/search", request);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<EventPage>())!;
        }
        var first = await Read(query);
        if (first.Zone != "Europe/Amsterdam" || first.Events.Count != 1 || first.NextCursor == null ||
            first.Events[0].Values != null || first.Events[0].ValuesTooLarge)
            throw new Exception("Search must return bounded metadata until the owner includes field values.");
        foreach (var other in new[] {
            query with { Text = "different", Cursor = first.NextCursor },
            query with { From = day.AddDays(-1), Cursor = first.NextCursor },
            query with { IncludeValues = true, Cursor = first.NextCursor },
            query with { Cursor = "invalid" }, query with { PageSize = 51 },
            query with { Text = "\0" },
            query with { From = day.AddDays(-366) }, query with { To = DateOnly.MaxValue },
        })
            if ((await api.PostAsJsonAsync("entries/search", other)).StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Invalid search limits and cursors from another selection must be rejected.");
        var next = await Read(query with { Cursor = first.NextCursor, PageSize = 5 });
        var matched = first.Events.Concat(next.Events).ToArray();
        if (next.NextCursor != null || !matched.Select(e => e.Id.ToString()[^1]).SequenceEqual("321") ||
            matched[^1].Label != "Earlier fixture label")
            throw new Exception("Search must keep tied instants, literal text, local boundaries and historical type labels.");
        var all = await Read(query with { Text = null, IncludeValues = true, PageSize = 25 });
        if (all.Events.Count != 5 || all.Events.Single(e => e.ValuesTooLarge).Values != null ||
            all.Events.Single(e => e.Id == matched[0].Id).Values?.GetProperty("ingredients")[0].String("name") != "%_Fixture")
            throw new Exception("Selected values must preserve nested wording and mark oversized entries.");
        await sql.ExecuteAsync("UPDATE entries SET values_json='{}' WHERE id=@id", new { id = matched[0].Id });
        var revised = await Read(query with { PageSize = 20 });
        if ((await Find(selection with { Direction = "last" }))?.Id != matched[1].Id)
            throw new Exception("The last occurrence must follow corrections to a nested field.");
        if (revised.Events.Count != 2 || revised.Events.Any(e => e.Id == matched[0].Id))
            throw new Exception("A fresh event search must use corrected values.");
        await sql.ExecuteAsync("""
            UPDATE entries SET values_json=jsonb_build_object('a', repeat('a',8000), 'b', repeat('b',8000),
                'c', repeat('c',8000), 'd', repeat('d',8000)) WHERE id=ANY(@ids)
            """, new { ids = matched.Select(e => e.Id).ToArray() });
        var rich = query with { Text = null, IncludeValues = true, PageSize = 50 };
        var richFirst = await Read(rich);
        var richSecond = await Read(rich with { Cursor = richFirst.NextCursor });
        var richThird = await Read(rich with { Cursor = richSecond.NextCursor });
        if (richFirst.NextCursor == null || richSecond.NextCursor == null || richThird.NextCursor != null ||
            richFirst.Events.Concat(richSecond.Events).Concat(richThird.Events).Select(e => e.Id).Distinct().Count() != 5)
            throw new Exception("Byte-limited pages must resume at the next undisclosed event.");
        await sql.ExecuteAsync("DELETE FROM entries WHERE type='fixture_search'; DELETE FROM entry_types WHERE key='fixture_search'");
        Console.WriteLine("OK scoped event search, nested literal matches, DST, tied times, corrections and bounded disclosure");
    }
}
