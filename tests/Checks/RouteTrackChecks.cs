using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using Life;

static class RouteTrackChecks
{
    public static async Task Run(HttpClient owner, HttpClient phone, Guid deviceId)
    {
        const string api = "/api/mobile/v1/routes/batch";
        const string full = "?from=2026-03-28&to=2026-03-30";
        const string day = "?from=2026-03-29&to=2026-03-29";
        var session = Guid.NewGuid();
        RouteSample Point(string when, long elapsed) => new(Guid.NewGuid(), session,
            DateTimeOffset.Parse(when).ToUnixTimeMilliseconds(), DateTimeOffset.Parse(when).AddSeconds(2).ToUnixTimeMilliseconds(),
            elapsed, 0, 0, 4, "test", true, "MOVING", 30, false, "Europe/Amsterdam", true);
        var before = Point("2026-03-28T22:59:59Z", 1);
        var start = Point("2026-03-28T23:00:00Z", 2);
        var end = Point("2026-03-29T21:59:59Z", 3);
        var after = Point("2026-03-29T22:00:00Z", 4);
        var batch = new RouteBatch(Guid.NewGuid(), Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), [before,start,end,after]);
        static void Check(bool success, string reason) { if (!success) throw new Exception(reason); }
        async Task<JsonElement> Send(RouteBatch input) {
            using var reply = await phone.PostAsJsonAsync(api, input);
            reply.EnsureSuccessStatusCode();
            return await reply.Content.ReadFromJsonAsync<JsonElement>();
        }
        Check((await owner.PostAsJsonAsync(api, batch)).StatusCode == HttpStatusCode.Unauthorized, "Route upload requires a device grant.");
        await Task.WhenAll(Send(batch), Send(batch));
        Check((await owner.GetFromJsonAsync<RouteTotals>("routes/summary"+full))!.Points == 4, "Concurrent route retries are idempotent.");
        var conflict = await Send(batch with { Points = [before with { Latitude = 5 }] });
        Check(conflict.GetProperty("conflicts")[0].GetGuid() == before.Id, "Conflicting point identities preserve their original content.");
        Check((await phone.GetAsync("routes/gpx"+full)).StatusCode == HttpStatusCode.Unauthorized, "Only the owner can download precise positions.");
        Check((await owner.GetFromJsonAsync<RouteTotals>("routes/summary"+day))!.Points == 2, "Route day uses both boundaries of a 23-hour local day.");
        const string mapDay = "location-history/day?day=2026-03-29";
        const string mapTiles = "location-history/basemap.pmtiles";
        Check((await phone.GetAsync(mapDay)).StatusCode == HttpStatusCode.Unauthorized
            && (await phone.GetAsync(mapTiles)).StatusCode == HttpStatusCode.Unauthorized,
            "Location history and same-origin map tiles require an owner session.");
        using (var rangeRequest = new HttpRequestMessage(HttpMethod.Get, mapTiles))
        {
            rangeRequest.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 7);
            using var response = await owner.SendAsync(rangeRequest);
            Check(response.StatusCode == HttpStatusCode.PartialContent && response.Headers.CacheControl?.NoStore == true
                && (await response.Content.ReadAsByteArrayAsync()).SequenceEqual("PMTiles\x03"u8.ToArray()),
                "The owner's map uses private same-origin byte ranges.");
        }
        var timeline = (await owner.GetFromJsonAsync<LocationTimelineDay>(mapDay))!;
        Check(timeline.LocalBasemap && timeline.Phone.Select(p => p.Id).SequenceEqual([start.Id,end.Id])
            && timeline.Phone.All(p => p.GapBefore && p.Mock), "The location day respects the DST boundaries and separates long gaps and mock fixes.");
        const string mobileDay = "/api/mobile/v1/location-history/day?day=2026-03-29";
        var permission = $"mobile-devices/{deviceId}/location-history";
        Check((await owner.GetAsync(mobileDay)).StatusCode == HttpStatusCode.Unauthorized
            && (await phone.GetAsync(mobileDay)).StatusCode == HttpStatusCode.Forbidden,
            "Location history requires an explicit read grant in addition to mobile pairing.");
        using (var attempt = new HttpRequestMessage(HttpMethod.Put, permission) { Content = JsonContent.Create(new LocationHistoryAccess(true)) })
            Check((await phone.SendAsync(attempt)).StatusCode == HttpStatusCode.Unauthorized,
                "A paired phone cannot grant itself access to personal location history.");
        (await owner.PutAsJsonAsync(permission, new LocationHistoryAccess(true))).EnsureSuccessStatusCode();
        using (var mobileResponse = await phone.GetAsync(mobileDay))
        {
            var shared = (await mobileResponse.Content.ReadFromJsonAsync<LocationTimelineDay>())!;
            Check(mobileResponse.Headers.CacheControl?.NoStore == true && !shared.LocalBasemap
                && shared.Zone == timeline.Zone && shared.Phone.SequenceEqual(timeline.Phone),
                "An enabled phone reads the same private time and location data as the web timeline.");
        }
        (await owner.PutAsJsonAsync(permission, new LocationHistoryAccess(false))).EnsureSuccessStatusCode();
        Check((await phone.GetAsync(mobileDay)).StatusCode == HttpStatusCode.Forbidden,
            "Revoking a phone's location access blocks further reads immediately.");
        var period = new RoutePeriod(new(2026,3,29), new(2026,3,29));
        async Task Erase() => (await owner.PostAsJsonAsync("routes/erase", period)).EnsureSuccessStatusCode();
        await Task.WhenAll(Send(batch), Erase());
        Check((await owner.GetFromJsonAsync<LocationTimelineDay>(mapDay))!.Phone.Count == 0,
            "Erased fixes disappear from the location map.");
        var replay = await Send(batch);
        Check(replay.GetProperty("erased").EnumerateArray().Select(p => p.GetGuid()).ToHashSet().SetEquals([start.Id,end.Id]), "Erased points stay erased on replay.");
        var exclusions = await phone.GetFromJsonAsync<JsonElement>("/api/mobile/v1/routes/exclusions");
        Check(exclusions.GetProperty("periods").EnumerateArray().Any(p => p.GetProperty("startMs").GetInt64()==start.ObservedAt &&
            p.GetProperty("endMs").GetInt64()==after.ObservedAt), "Phones receive the exact half-open erasure window.");
        var gpx = XDocument.Parse(await owner.GetStringAsync("routes/gpx"+full));
        XNamespace ns = "http://www.topografix.com/GPX/1/1";
        Check(gpx.Descendants(ns+"trkseg").Count()==2 && gpx.Descendants(ns+"trkpt").Count()==2,
            "GPX preserves both retained fixes and breaks the segment across a deletion.");
    }
}
