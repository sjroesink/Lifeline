using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dapper;
using Life;
using Npgsql;

internal static class LocationTripSearchChecks
{
    const string Path = "location-history/trips/search";
    static readonly DateOnly First = new(2011, 2, 5);
    static readonly DateOnly Last = new(2011, 2, 20);
    static readonly long Start = DateTimeOffset.Parse("2011-02-05T10:00:00Z").ToUnixTimeMilliseconds();

    static async Task<TripSearchPage> Search(HttpClient owner, TripSearchQuery query)
    {
        using var response = await owner.PostAsJsonAsync(Path, query);
        if (!response.IsSuccessStatusCode)
            throw new Exception($"Trip search failed with HTTP {(int)response.StatusCode}.");
        return (await response.Content.ReadFromJsonAsync<TripSearchPage>())!;
    }

    internal static async Task Run(HttpClient owner, NpgsqlConnection sql)
    {
        var fixture = new ManualTripEdit(Guid.NewGuid(), "Fixture early overnight tram", Start,
            Start + 18 * 3600000, 52.1, 5.2, 52.15, 5.3, "IN_TRAM");
        using (var added = await owner.PostAsJsonAsync("location-history/manual-trips", fixture))
            added.EnsureSuccessStatusCode();
        await sql.ExecuteAsync("""
            INSERT INTO manual_location_trips(id,name,start_ms,end_ms,latitude,longitude,end_latitude,end_longitude,mode,revision)
            SELECT gen_random_uuid(),'Fixture search ride '||i,@at,@at+60000,52.1,5.2,52.3,5.4,'CYCLING',gen_random_uuid()
            FROM generate_series(1,28) i
            """, new { at = Start + 3_600_000 });
        const string payload = """
            {"semanticSegments":[
              {"startTime":"2011-02-05T12:15:00Z","endTime":"2011-02-05T13:00:00Z",
               "activity":{"start":{"latLng":"52.1°, 5.2°"},"end":{"latLng":"52.3°, 5.4°"},"topCandidate":{"type":"IN_BUS"}}},
              {"startTime":"2011-02-05T13:15:00Z","endTime":"2011-02-05T13:30:00Z",
               "activity":{"start":{"latLng":"52.1°, 5.2°"},"end":{"latLng":"52.3°, 5.4°"},"topCandidate":{"type":"ON_FOOT"}}}
            ]}
            """;
        const string imports = "location-history/google/";
        static HttpContent JsonFile(string value)
        {
            var file = new StringContent(value, Encoding.UTF8);
            file.Headers.ContentType = new("application/json");
            return file;
        }
        using (var preview = await owner.PostAsync(imports + "preview", JsonFile(payload)))
        {
            var manifest = await preview.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
            using var confirm = new HttpRequestMessage(HttpMethod.Post, imports + "import") { Content = JsonFile(payload) };
            confirm.Headers.IfMatch.ParseAdd($"\"{manifest.String("digest")}\"");
            (await owner.SendAsync(confirm)).EnsureSuccessStatusCode();
        }
        var google = new TripSearchQuery(From: First, To: First, Source: "google");
        var bus = (await Search(owner, google with { Mode = "IN_BUS" })).Trips.Single();
        (await owner.PostAsJsonAsync("location-history/trip-mode", new TripModeEdit(bus.Day, bus.Id, "IN_TRAIN", null))).EnsureSuccessStatusCode();
        var train = (await Search(owner, google with { Mode = "IN_TRAIN" })).Trips.Single();
        if (!train.ModeCorrected || train.Id != bus.Id || (await Search(owner, google with { Mode = "IN_BUS" })).Trips.Count != 0 ||
            (await Search(owner, google with { Mode = "WALKING" })).Trips.Count != 1)
            throw new Exception("Trip searches use corrected modes and normalize the walking alias.");

        var nameQuery = new TripSearchQuery(Term: "OVERNIGHT", From: First.AddDays(1), To: First.AddDays(1), Mode: "IN_TRAM");
        var manual = (await Search(owner, nameQuery)).Trips.Single();
        if (manual.Source != "manual" || manual.Id != $"manual-trip-{fixture.Id:N}" || manual.Day != First.AddDays(1) ||
            manual.StartMs != Start)
            throw new Exception("A named trip can be opened from the later day of an overnight interval.");

        var sameTime = new TripSearchQuery(Term: "fixture search", From: First, To: First, Mode: "CYCLING", Source: "manual");
        var firstPage = await Search(owner, sameTime);
        var secondPage = await Search(owner, sameTime with { Cursor = firstPage.NextCursor });
        if (firstPage.Trips.Count != 25 || firstPage.NextCursor == null || secondPage.Trips.Count != 3 || secondPage.NextCursor != null ||
            firstPage.Trips.Concat(secondPage.Trips).Select(trip => trip.Id).Distinct().Count() != 28 ||
            (await owner.PostAsJsonAsync(Path, sameTime with { Cursor = firstPage.NextCursor, Mode = "WALKING" })).StatusCode != HttpStatusCode.BadRequest ||
            (await owner.PostAsJsonAsync(Path, google with { Term = "a name" })).StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("Stable trip cursors cover tied start times and stay bound to the exact search filter.");

        await sql.ExecuteAsync("""
            WITH sessions(day, session) AS MATERIALIZED (SELECT day,gen_random_uuid() FROM generate_series(0,15) day),
            samples AS (
                SELECT @at+day*86400000::bigint AS observed,session,52.1 AS lat,true AS gap,false AS mock FROM sessions
                UNION ALL SELECT @at+60000,session,52.102,false,false FROM sessions WHERE day=0
                UNION ALL SELECT @at+86400000+60000,session,52.102,false,true FROM sessions WHERE day=1
            )
            INSERT INTO route_points(device_id,id,session_id,observed_ms,received_ms,elapsed_nanos,latitude,longitude,
                accuracy_meters,provider,precise_permission,profile,interval_seconds,gap_before,zone,mock,accepted_by,ingested_at)
            SELECT @device,gen_random_uuid(),session,observed,observed,(observed-@at)*1000000+1,lat,5.2,
                3,'fixture',true,'MOVING',60,gap,'UTC',mock,@device,now() FROM samples
            """, new { device = Guid.NewGuid(), at = Start });
        var phone = new TripSearchQuery(From: First, To: Last, Mode: "CYCLING", Source: "phone");
        var empty = await Search(owner, phone);
        if (empty.Trips.Count != 0 || empty.NextCursor == null)
            throw new Exception("Phone search advertises a continuation when a bounded page has no matching trips.");
        var older = await Search(owner, phone with { Cursor = empty.NextCursor });
        var result = older.Trips.Single();
        var open = await owner.GetFromJsonAsync<LocationTimelineDay>($"location-history/day?day={result.Day:yyyy-MM-dd}&visit={result.Id}");
        if (older.NextCursor != null || result.Day != First || result.Source != "phone" ||
            open?.PhoneActivity.SingleOrDefault(item => item.Id == result.Id)?.TravelEstimate?.Mode != "CYCLING")
            throw new Exception("A phone trip found on a later page can be opened and retains the mode shown on the map.");
        var combined = new TripSearchQuery(From: First, To: Last);
        var combinedFirst = await Search(owner, combined);
        var combinedNext = await Search(owner, combined with { Cursor = combinedFirst.NextCursor });
        var combinedEnd = await Search(owner, combined with { Cursor = combinedNext.NextCursor });
        var all = combinedFirst.Trips.Concat(combinedNext.Trips).Concat(combinedEnd.Trips).ToArray();
        if (combinedFirst.Trips.Count != 0 || combinedNext.Trips.Count != 25 || combinedEnd.NextCursor != null ||
            all.Length != 32 || all.Select(trip => trip.Id).Distinct().Count() != 32 ||
            !all.Select(trip => trip.Source).ToHashSet().SetEquals(["manual", "google", "phone"]))
            throw new Exception($"Combined trip pages introduce neither gaps nor duplicates. Page sizes: " +
                $"{combinedFirst.Trips.Count}, {combinedNext.Trips.Count}, {combinedEnd.Trips.Count}; " +
                $"last cursor: {combinedEnd.NextCursor != null}; distinct trips: {all.Select(trip => trip.Id).Distinct().Count()}; " +
                $"sources: {string.Join(", ", all.GroupBy(trip => trip.Source).Select(group => group.Key + "=" + group.Count()))}.");
        (await owner.PostAsJsonAsync("routes/erase", new RoutePeriod(First, First))).EnsureSuccessStatusCode();
        if ((await Search(owner, nameQuery)).Trips.Count != 0 ||
            (await Search(owner, google)).Trips.Count != 0 ||
            (await Search(owner, phone with { To = First })).Trips.Count != 0)
            throw new Exception("A removed interval no longer appears in any trip search source.");
        Console.WriteLine("OK trip search aliases, mode corrections, overnight focus, tied cursors, phone paging and erasure");
    }
}
