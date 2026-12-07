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
        Check(timeline.Hours is { Count: 23 } spring && spring.All(row => !row.Phone && !row.Erased)
            && spring[0].StartMs == start.ObservedAt && spring[^1].EndMs == after.ObservedAt,
            "Spring-forward has 23 half-open hours, and simulated fixes cannot mark an hour.");
        const string mobileDay = "/api/mobile/v1/location-history/day?day=2026-03-29";
        const string mobileMonth = "/api/mobile/v1/location-history/month?month=2026-03-01";
        const string mobilePlaces = "/api/mobile/v1/location-history/places";
        const string mobileTravel = "/api/mobile/v1/location-history/travel-summary" + day;
        const string mobileVisitMap = "/api/mobile/v1/location-history/visit-map" + day;
        var permission = $"mobile-devices/{deviceId}/location-history";
        Check((await owner.GetAsync(mobileDay)).StatusCode == HttpStatusCode.Unauthorized
            && (await phone.GetAsync(mobileDay)).StatusCode == HttpStatusCode.Forbidden
            && (await phone.GetAsync(mobileMonth)).StatusCode == HttpStatusCode.Forbidden
            && (await phone.GetAsync(mobileTravel)).StatusCode == HttpStatusCode.Forbidden
            && (await phone.GetAsync(mobileVisitMap)).StatusCode == HttpStatusCode.Forbidden
            && (await owner.GetAsync(mobileTravel)).StatusCode == HttpStatusCode.Unauthorized,
            "Location history requires an explicit read grant in addition to mobile pairing.");
        const string search = "/api/mobile/v1/location-history/search";
        var searchQuery = new LocationSearchQuery("Fixture");
        Check((await owner.PostAsJsonAsync(search, searchQuery)).StatusCode == HttpStatusCode.Unauthorized
            && (await phone.PostAsJsonAsync(search, searchQuery)).StatusCode == HttpStatusCode.Forbidden
            && (await phone.GetAsync(mobilePlaces)).StatusCode == HttpStatusCode.Forbidden
            && (await owner.GetAsync(mobilePlaces)).StatusCode == HttpStatusCode.Unauthorized,
            "The same location read grant controls place search.");
        using (var attempt = new HttpRequestMessage(HttpMethod.Put, permission) { Content = JsonContent.Create(new LocationHistoryAccess(true)) })
            Check((await phone.SendAsync(attempt)).StatusCode == HttpStatusCode.Unauthorized,
                "A paired phone cannot grant itself access to personal location history.");
        (await owner.PutAsJsonAsync(permission, new LocationHistoryAccess(true))).EnsureSuccessStatusCode();
        using (var response = await phone.GetAsync(mobilePlaces))
            Check(response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore == true,
                "A paired phone can read saved places privately when the owner grants location history access.");
        using (var response = await phone.GetAsync(mobileMonth))
        {
            var month = (await response.Content.ReadFromJsonAsync<LocationCalendarMonth>())!;
            Check(response.Headers.CacheControl?.NoStore == true && month.Days.Count == 31 &&
                month.Days.All(day => !day.Phone), "The private calendar omits simulated points.");
        }
        using (var mobileResponse = await phone.GetAsync(mobileDay))
        {
            var shared = (await mobileResponse.Content.ReadFromJsonAsync<LocationTimelineDay>())!;
            Check(mobileResponse.Headers.CacheControl?.NoStore == true && !shared.LocalBasemap
                && shared.Zone == timeline.Zone && shared.Phone.SequenceEqual(timeline.Phone)
                && shared.Hours!.SequenceEqual(timeline.Hours!)
                && shared.Navigation == timeline.Navigation && shared.Navigation is { Previous: null, Next: null },
                "An enabled phone reads the same private time and location data as the web timeline.");
        }
        var savedRevision = await OfflineRevision(phone, mobileDay);
        Check(savedRevision == await OfflineRevision(phone, mobileDay), "Reading location history repeatedly keeps its offline revision stable.");
        var writePermission = $"mobile-devices/{deviceId}/location-name-edit";
        var correctionPermission = $"mobile-devices/{deviceId}/location-correction-edit";
        await CheckRepeatedLocationHours(owner, phone, Send, batch.InstallationKey);
        await CheckActivity(owner, phone, Send, batch.InstallationKey, writePermission, correctionPermission);
        await CheckTripMatches(owner, phone, Send, batch.InstallationKey);
        await CheckTravelSummary(owner, phone);
        var savedPlaceReport = await CheckPlaceSummary(owner, phone, Send, batch.InstallationKey);
        await CheckSavedPlaceRhythm(owner, phone, Send, batch.InstallationKey);
        (await owner.PutAsJsonAsync(permission, new LocationHistoryAccess(false))).EnsureSuccessStatusCode();
        using (var denied = await phone.GetAsync(mobileDay))
            Check(denied.StatusCode == HttpStatusCode.Forbidden && !denied.Headers.Contains("X-Life-Location-Revision"),
                "Revoking location access blocks the report and its offline revision immediately.");
        Check((await phone.GetAsync(mobileMonth)).StatusCode == HttpStatusCode.Forbidden,
            "Revoked devices cannot read location availability by month.");
        Check((await phone.GetAsync(mobileTravel)).StatusCode == HttpStatusCode.Forbidden,
            "Revoked devices cannot read travel duration reports.");
        Check((await phone.GetAsync(mobileVisitMap)).StatusCode == HttpStatusCode.Forbidden,
            "Revoked devices cannot read places on the period map.");
        Check((await phone.PostAsJsonAsync(search, searchQuery)).StatusCode == HttpStatusCode.Forbidden,
            "Revoked devices cannot find location information through search.");
        Check((await phone.GetAsync(mobilePlaces)).StatusCode == HttpStatusCode.Forbidden,
            "Revoked devices cannot read saved places.");
        Check((await phone.GetAsync("/api/mobile/v1/" + savedPlaceReport)).StatusCode == HttpStatusCode.Forbidden,
            "Revoked devices cannot read the saved place period overview.");
        (await owner.PutAsJsonAsync(permission, new LocationHistoryAccess(true))).EnsureSuccessStatusCode();
        var reenabled = (await phone.GetFromJsonAsync<LocationTimelineDay>(mobileDay))!;
        Check(!reenabled.CanEditVisitNames && !reenabled.CanEditLocationCorrections,
            "Revoking location reads also clears the separate write grants.");
        var beforePeriodErase = await OfflineRevision(phone, mobileDay);
        var period = new RoutePeriod(new(2026,3,29), new(2026,3,29));
        async Task Erase() => (await owner.PostAsJsonAsync("routes/erase", period)).EnsureSuccessStatusCode();
        await Task.WhenAll(Send(batch), Erase());
        var erasedDay = (await owner.GetFromJsonAsync<LocationTimelineDay>(mapDay))!;
        Check(erasedDay.Phone.Count == 0 && erasedDay.Hours!.All(row => row.Erased && !row.Phone && !row.Google && !row.Manual),
            "Erased fixes disappear and the exact local day retains only the erased-hour indicators.");
        Check(beforePeriodErase != await OfflineRevision(phone, mobileDay), "A route period erasure invalidates offline location copies.");
        (await owner.PutAsJsonAsync(permission, new LocationHistoryAccess(false))).EnsureSuccessStatusCode();
        var afterErasure = (await owner.GetFromJsonAsync<LocationCalendarMonth>("location-history/month?month=2026-03-01"))!;
        Check(afterErasure.Days[28] is { Day: 29, Phone: false, Erased: true },
            "The 23-hour erased date appears on its correct calendar day.");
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

    static async Task<string> CheckPlaceSummary(HttpClient owner, HttpClient phone, Func<RouteBatch, Task<JsonElement>> send,
        string installationKey)
    {
        const string fixture = """
            {"semanticSegments":[
              {"startTime":"2025-10-25T21:50:00Z","endTime":"2025-10-26T01:10:00Z","visit":{"topCandidate":{
                "name":"Fixture overnight place","placeId":"fixture-overview-a","placeLocation":{"latLng":"51.1°, 4.1°"}}}},
              {"startTime":"2025-10-26T09:00:00Z","endTime":"2025-10-26T09:12:00Z","visit":{"topCandidate":{
                "name":"Fixture daytime return","placeId":"fixture-overview-a","placeLocation":{"latLng":"51.1°, 4.1°"}}}},
              {"startTime":"2025-10-26T13:00:00Z","endTime":"2025-10-26T13:20:00Z","visit":{"topCandidate":{
                "name":"Fixture other identity","placeId":"fixture-overview-b","placeLocation":{"latLng":"51.1°, 4.1°"}}}},
              {"startTime":"2025-10-27T09:00:00Z","endTime":"2025-10-27T09:20:00Z","visit":{"topCandidate":{
                "name":"Fixture erased visit","placeId":"fixture-overview-a","placeLocation":{"latLng":"51.1°, 4.1°"}}}}
            ]}
            """;
        long At(string utc) => DateTimeOffset.Parse(utc).ToUnixTimeMilliseconds();
        var bytes = System.Text.Encoding.UTF8.GetBytes(fixture);
        var preview = await GoogleTimelineDeviceChecks.Upload(owner, "preview", bytes);
        await GoogleTimelineDeviceChecks.Upload(owner, "import", bytes, preview.Digest);
        var original = (await owner.GetFromJsonAsync<LocationTimelineDay>("location-history/day?day=2025-10-25"))!
            .Google.Single(row => row.PlaceId == "fixture-overview-a");
        (await owner.PostAsJsonAsync("location-history/visit-name",
            new VisitNameEdit(new(2025, 10, 25), original.Id, "Fixture place summary", null, true))).EnsureSuccessStatusCode();
        var saved = (await owner.GetFromJsonAsync<LocationPlaceDirectoryReport>("location-history/places"))!
            .Places.Single(place => place.Name == "Fixture place summary");
        var session = Guid.NewGuid();
        var time = At("2025-10-26T09:00:00Z");
        await send(new RouteBatch(Guid.NewGuid(), installationKey, new[] { 0, 6, 12 }.Select(minutes =>
            new RouteSample(Guid.NewGuid(), session, time + minutes * 60_000, time + minutes * 60_000,
                (minutes + 1L) * 60_000_000_000, 51.1, 4.1, 4, "test", true, "MOVING", 360, false, "Europe/Amsterdam", false)).ToArray()));
        (await owner.PostAsJsonAsync("location-history/manual-visits", new ManualVisitEdit(Guid.NewGuid(),
            "Fixture overlapping note", time + 180_000, time + 480_000, 51.1, 4.1))).EnsureSuccessStatusCode();
        (await owner.PostAsJsonAsync("location-history/manual-visits", new ManualVisitEdit(Guid.NewGuid(),
            "Fixture unknown departure", time + 3_600_000, time + 3_600_000, 51.1, 4.1))).EnsureSuccessStatusCode();
        (await owner.PostAsJsonAsync("routes/erase",
            new RoutePeriod(new(2025, 10, 27), new(2025, 10, 27)))).EnsureSuccessStatusCode();
        var path = $"location-history/place-summary?place={saved.Id}&from=2025-10-25&to=2025-10-28";
        var report = (await owner.GetFromJsonAsync<SavedPlaceSummaryReport>(path))!;
        if (report.Zone != "Europe/Amsterdam" || report.Days.Count != 4 ||
            report.Days[0] is not { Visits: 1, StayMs: 600_000, DepartureMs: null } ||
            report.Days[0].ArrivalMs != At("2025-10-25T21:50:00Z") ||
            report.Days[1] is not { Visits: 3, StayMs: 12_120_000, UnknownEnd: true, Estimated: false } ||
            report.Days[1].ArrivalMs != time || report.Days[1].DepartureMs != time + 720_000 ||
            report.Days[2] is not { Visits: 0, Erased: true, StayMs: null } ||
            report.Days[3] is not { Visits: 0, HasLocationData: false, StayMs: null })
            throw new Exception("Saved place summaries split the DST night, combine overlapping evidence and distinguish unknown and erased days.");
        using var mobile = await phone.GetAsync("/api/mobile/v1/" + path);
        if (mobile.Headers.CacheControl?.NoStore != true ||
            !(await mobile.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<SavedPlaceSummaryReport>())!.Days.SequenceEqual(report.Days))
            throw new Exception("A paired phone uses the same private saved place summary as the web.");
        if ((await owner.GetAsync(path.Replace("2025-10-28", "2025-12-01"))).StatusCode != HttpStatusCode.BadRequest ||
            (await owner.GetAsync(path.Replace(saved.Id.ToString(), Guid.NewGuid().ToString()))).StatusCode != HttpStatusCode.NotFound)
            throw new Exception("Place summaries require an existing place and a bounded range.");
        Console.WriteLine("OK saved place summary clips a DST visit, combines matched evidence, and keeps unknown and erased days distinct");
        await CheckVisitMap(owner, phone, original.Id);
        return path;
    }

    static async Task CheckVisitMap(HttpClient owner, HttpClient phone, string overnightId)
    {
        await ImportTimeline(owner, """
            {"semanticSegments":[{"startTime":"2025-10-28T09:00:00Z","endTime":"2025-10-28T09:10:00Z",
              "visit":{"topCandidate":{"name":"Fixture unlocated stop","placeId":"fixture-map-unlocated"}}}]}
            """);
        const string path = "location-history/visit-map?from=2025-10-25&to=2025-10-28";
        var report = (await owner.GetFromJsonAsync<VisitMapReport>(path))!;
        var pin = report.Pins.Single();
        if (!report.LocalBasemap || report.Truncated || report.DaysWithData != 3 || report.ErasedDays != 1
            || pin.Latitude != 51.1 || pin.Longitude != 4.1 || pin.Visits.Count != 5
            || pin.Visits.Count(visit => visit.Source == "matched") != 1
            || pin.Visits.Count(visit => visit.Source == "manual") != 2
            || pin.Visits.Single(visit => visit.Id == overnightId).Day != new DateOnly(2025, 10, 25)
            || report.Unmapped.Single().Name != "Fixture unlocated stop")
            throw new Exception("The map groups co-located pins, pairs Google and phone stops, and preserves visits without coordinates.");
        using var shared = await phone.GetAsync("/api/mobile/v1/" + path);
        var mobile = (await shared.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<VisitMapReport>())!;
        if (mobile.LocalBasemap || shared.Headers.CacheControl?.NoStore != true ||
            !mobile.Pins.Single().Visits.SequenceEqual(pin.Visits) || !mobile.Unmapped.SequenceEqual(report.Unmapped))
            throw new Exception("A granted phone can read the same private visit map.");
        var during = (await owner.GetFromJsonAsync<VisitMapReport>(path.Replace("2025-10-25", "2025-10-26")))!;
        if (during.Pins.Single().Visits.Single(visit => visit.Id == overnightId).Day != new DateOnly(2025, 10, 26) ||
            (await owner.GetAsync(path.Replace("2025-10-28", "2025-11-25"))).StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("An ongoing visit opens the first selected day and ranges remain bounded.");
        var record = (await owner.GetFromJsonAsync<LocationTimelineDay>("location-history/day?day=2025-10-26"))!
            .Google.Single(row => row.PlaceId == "fixture-overview-b");
        (await owner.PostAsJsonAsync("location-history/visit-position",
            new VisitPositionEdit(new(2025, 10, 26), record.Id, 51.5, 4.1, null))).EnsureSuccessStatusCode();
        var corrected = (await owner.GetFromJsonAsync<VisitMapReport>(path))!;
        if (corrected.Pins.Count != 2 || corrected.Pins.Single(value => value.Latitude == 51.5).Visits.Single().Id != record.Id)
            throw new Exception("A corrected visit uses its current pin in the period map.");
        var first = DateTimeOffset.Parse("2013-04-04T06:00:00Z");
        var dense = JsonSerializer.Serialize(new
        {
            semanticSegments = Enumerable.Range(0, 361).Select(index => new
            {
                startTime = first.AddMinutes(index),
                endTime = first.AddMinutes(index).AddSeconds(30),
                visit = new { topCandidate = new { name = $"Fixture map cap {index}", placeLocation = new { latLng = "51.2°, 4.2°" } } },
            }),
        });
        await ImportTimeline(owner, dense);
        var limited = (await owner.GetFromJsonAsync<VisitMapReport>("location-history/visit-map?from=2013-04-04&to=2013-04-04"))!;
        var latest = limited.Pins.Single().Visits;
        if (!limited.Truncated || latest.Count != 360 || latest[0].Name != "Fixture map cap 360" || latest[^1].Name != "Fixture map cap 1")
            throw new Exception("The map caps a dense day and retains its latest visits.");
        Console.WriteLine("OK bounded private visit map, co-located visits, matched stops, corrections and overnight drilldown");
    }

    static async Task CheckSavedPlaceRhythm(HttpClient owner, HttpClient phone, Func<RouteBatch, Task<JsonElement>> send,
        string installationKey)
    {
        static long At(string instant) => DateTimeOffset.Parse(instant).ToUnixTimeMilliseconds();
        await ImportTimeline(owner, """
            {"semanticSegments":[{"startTime":"2025-11-01T23:40:00+01:00","endTime":"2025-11-02T00:00:00+01:00",
              "visit":{"topCandidate":{"name":"Fixture rhythm anchor","placeId":"fixture-rhythm","placeLocation":{"latLng":"51.2°, 4.2°"}}}}]}
            """);
        var anchorDay = new DateOnly(2025, 11, 1);
        var anchor = (await owner.GetFromJsonAsync<LocationTimelineDay>("location-history/day?day=2025-11-01"))!
            .Google.Single(row => row.PlaceId == "fixture-rhythm");
        (await owner.PostAsJsonAsync("location-history/visit-name",
            new VisitNameEdit(anchorDay, anchor.Id, "Fixture saved rhythm", null, true))).EnsureSuccessStatusCode();
        var place = (await owner.GetFromJsonAsync<LocationPlaceDirectoryReport>("location-history/places"))!
            .Places.Single(value => value.Name == "Fixture saved rhythm");

        foreach (var (start, end) in new[]
        {
            ("2025-11-02T08:00+01:00", "2025-11-02T08:15+01:00"),
            ("2025-11-09T23:35+01:00", "2025-11-09T23:55+01:00"),
            ("2025-11-16T00:01+01:00", "2025-11-16T00:04+01:00"),
            ("2025-11-23T00:03+01:00", "2025-11-23T00:08+01:00"),
            ("2025-11-23T15:00+01:00", "2025-11-23T15:15+01:00"),
        })
            (await owner.PostAsJsonAsync("location-history/manual-visits", new ManualVisitEdit(Guid.NewGuid(),
                "Fixture routine visit", At(start), At(end), 51.2, 4.2))).EnsureSuccessStatusCode();

        async Task PhoneStop(string date, params (int Minute, double Latitude)[] points)
        {
            var start = At(date);
            var session = Guid.NewGuid();
            await send(new RouteBatch(Guid.NewGuid(), installationKey, points.Select(point =>
                new RouteSample(Guid.NewGuid(), session, start + point.Minute * 60_000L, start + point.Minute * 60_000L,
                    (point.Minute + 1L) * 60_000_000_000, point.Latitude, 4.2, 4,
                    "fixture", true, "MOVING", 360, point.Minute == 0, "Europe/Amsterdam", false)).ToArray()));
        }
        await PhoneStop("2025-11-03T06:55Z", (0, 51.203), (2, 51.2), (8, 51.2), (10, 51.203));
        await PhoneStop("2025-11-04T06:55Z", (0, 51.203), (2, 51.2), (8, 51.2));

        var path = $"location-history/place-summary?place={place.Id}&from=2025-11-02&to=2025-11-23";
        var report = (await owner.GetFromJsonAsync<SavedPlaceSummaryReport>(path))!;
        var midnight = At("2025-11-02T00:00+01:00");
        if (report.Days[0].FirstDeparture != new SavedPlaceTransition(anchor.Id, anchorDay, midnight, midnight)
            || report.Days[1].FirstDeparture is not { Estimated: true } left
            || left.FromMs != At("2025-11-03T07:03Z") || left.ToMs != At("2025-11-03T07:05Z")
            || report.Days[1].LastArrival is not { Estimated: true } arrived
            || arrived.FromMs != At("2025-11-03T06:55Z") || arrived.ToMs != At("2025-11-03T06:57Z")
            || report.Days[2].FirstDeparture != null || report.Days[2].LastArrival?.Estimated != true
            || report.Weekdays[0].Departure != new SavedPlaceClockPattern(1, 1)
            || report.Weekdays[6].Departure != new SavedPlaceClockPattern(4, 0, 2, 1435, 8)
            || report.Weekdays[6].Arrival != new SavedPlaceClockPattern(4, 0, Dispersed: true))
            throw new Exception("Saved place transitions use bounded GPS evidence, local midnight and circular weekday times.");
        using var shared = await phone.GetAsync("/api/mobile/v1/" + path);
        if (!(await shared.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<SavedPlaceSummaryReport>())!.Weekdays.SequenceEqual(report.Weekdays))
            throw new Exception("Mobile and web show the same weekday pattern for a saved place.");
        var erased = new DateOnly(2025, 11, 9);
        (await owner.PostAsJsonAsync("routes/erase", new RoutePeriod(erased, erased))).EnsureSuccessStatusCode();
        var after = (await owner.GetFromJsonAsync<SavedPlaceSummaryReport>(path))!;
        if (after.Weekdays[6].Departure != new SavedPlaceClockPattern(3, 0, 4, 0, 8) ||
            after.Days.Single(row => row.Day == erased) is not { Erased: true, FirstDeparture: null, LastArrival: null })
            throw new Exception("An erased day must no longer contribute to place rhythm.");
        Console.WriteLine("OK saved place rhythm uses the next local midnight, phone transitions, circular weeks, small samples and erasure");
    }

    static async Task<string> OfflineRevision(HttpClient phone, string path)
    {
        using var response = await phone.GetAsync(path);
        response.EnsureSuccessStatusCode();
        var revision = response.Headers.GetValues("X-Life-Location-Revision").Single();
        if (revision.Length != 64 || !revision.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F')
            || response.Headers.CacheControl?.NoStore != true)
            throw new Exception("A private device gets one opaque offline revision without enabling HTTP caching.");
        return revision;
    }

    static async Task CheckRepeatedLocationHours(HttpClient owner, HttpClient phone, Func<RouteBatch, Task<JsonElement>> send, string key)
    {
        const string day = "2020-10-25";
        const string path = "location-history/day?day=" + day;
        const string imported = """
            {"semanticSegments":[{"startTime":"2020-10-25T02:25:00+02:00","endTime":"2020-10-25T03:00:00+01:00",
            "visit":{"topCandidate":{"name":"Fixture clock change","placeLocation":{"latLng":"52°, 5°"}}}}]}
            """;
        await ImportTimeline(owner, imported);

        static long At(string instant) => DateTimeOffset.Parse(instant).ToUnixTimeMilliseconds();
        var secondOccurrence = At("2020-10-25T01:00:00Z");
        var manualStart = secondOccurrence + 15 * 60_000L;
        (await owner.PostAsJsonAsync("location-history/manual-visits",
            new ManualVisitEdit(Guid.NewGuid(), "Fixture repeated-hour stop", manualStart, manualStart, 52.1, 5.1)))
            .EnsureSuccessStatusCode();
        var session = Guid.NewGuid();
        RouteSample Point(long at, long elapsed, bool mock) => new(Guid.NewGuid(), session, at, at, elapsed,
            52, 5, 6, "fixture", true, "MOVING", 30, true, "Europe/Amsterdam", mock);
        await send(new RouteBatch(Guid.NewGuid(), key, [Point(secondOccurrence - 1, 1, true), Point(secondOccurrence, 2, false)]));

        var report = (await owner.GetFromJsonAsync<LocationTimelineDay>(path))!;
        var mobile = (await phone.GetFromJsonAsync<LocationTimelineDay>("/api/mobile/v1/" + path))!;
        var hours = report.Hours!;
        if (hours.Count != 25 || hours.Zip(hours.Skip(1)).Any(pair => pair.First.EndMs != pair.Second.StartMs)
            || hours[2] is not { Google: true, Phone: false, Manual: false, Erased: false }
            || hours[2].StartMs != At("2020-10-25T00:00:00Z")
            || hours[3] is not { Google: true, Phone: true, Manual: true, Erased: false }
            || hours[3].StartMs != secondOccurrence
            || hours[4] is not { Google: false, Phone: false, Manual: false, Erased: false }
            || !hours.SequenceEqual(mobile.Hours!))
            throw new Exception("Repeated hours must stay distinct, use half-open edges, and describe each retained source on both clients.");
    }

    static async Task CheckTripMatches(HttpClient owner, HttpClient phone, Func<RouteBatch, Task<JsonElement>> send, string key)
    {
        var start = DateTimeOffset.Parse("2011-06-04T21:55:00Z").ToUnixTimeMilliseconds();
        var session = Guid.NewGuid();
        RouteSample Point(int index) => new(Guid.NewGuid(), session, start + index * 120_000L, start + index * 120_000L,
            (index + 1) * 120_000_000_000L, 52.1 + index * .003, 5.1, 4, "fixture", true,
            "MOVING", 120, index == 0, "Europe/Amsterdam", false);
        await send(new RouteBatch(Guid.NewGuid(), key, Enumerable.Range(0, 6).Select(Point).ToArray()));
        await ImportTimeline(owner, """
            {"semanticSegments":[{"startTime":"2011-06-04T21:54:00Z","endTime":"2011-06-04T22:06:00Z",
              "activity":{"start":{"latLng":"52.1005°, 5.1°"},"end":{"latLng":"52.1155°, 5.1°"},
                "topCandidate":{"type":"IN_TRAIN"}}}]}
            """);
        const string path = "location-history/day?day=";
        var earlier = (await owner.GetFromJsonAsync<LocationTimelineDay>(path + "2011-06-04"))!;
        var later = (await owner.GetFromJsonAsync<LocationTimelineDay>(path + "2011-06-05"))!;
        var mobile = (await phone.GetFromJsonAsync<LocationTimelineDay>("/api/mobile/v1/" + path + "2011-06-05"))!;
        var google = earlier.Google.Single(row => row.Kind == "trip");
        var trip = earlier.PhoneActivity.Single(row => row.Kind == "trip");
        var pair = new LocationTripMatch(google.Id, trip.Id);
        if (earlier.TripMatches!.Single() != pair || later.TripMatches!.Single() != pair || mobile.TripMatches!.Single() != pair
            || google.RouteEvidence != null || trip.Path.Count != 6 || google.Category != "IN_TRAIN")
            throw new Exception("A matched trip over midnight keeps both source representations on both clients and dates.");
        const string durationPath = "location-history/travel-summary?from=2011-06-04&to=2011-06-05";
        var pairedDuration = (await owner.GetFromJsonAsync<TravelSummaryReport>(durationPath))!;
        if (pairedDuration.Days.Any(day => day.Modes.Count != 1 || day.Modes.GetValueOrDefault("IN_TRAIN") != new TravelDuration(360_000, 0)))
            throw new Exception("A matched travel interval uses the imported mode once on each side of local midnight.");

        foreach (var unpaired in new[]
        {
            trip with { StartMs = trip.StartMs + 4 * 60_000 },
            trip with { StartMs = trip.StartMs - 7 * 60_000 },
            trip with { Path = trip.Path.Reverse().ToArray() },
            trip with { Path = [] },
            trip with { Path = [trip.Path[0], new(52.118, 5.1)] },
            trip with { Kind = "gap" },
        })
            if (LocationTripMatch.Find([google], [unpaired]).Count != 0)
                throw new Exception("Short overlaps, inconsistent times or endpoints, and missing routes must leave trips unpaired.");
        if (LocationTripMatch.Find([google, google with { Id = "another-google-trip" }], [trip]).Count != 0
            || LocationTripMatch.Find([google], [trip, trip with { Id = "another-phone-trip" }]).Count != 0
            || LocationTripMatch.Find([google with { EndLatitude = null }], [trip]).Count != 0)
            throw new Exception("A trip match must be unambiguous and have both imported endpoints.");

        using var erase = new HttpRequestMessage(HttpMethod.Delete, "location-history/google/records/" + google.Id);
        erase.Headers.IfMatch.ParseAdd($"\"{google.Id}\"");
        const string otherDay = "/api/mobile/v1/location-history/day?day=2011-06-03";
        var before = await OfflineRevision(phone, otherDay);
        (await owner.SendAsync(erase)).EnsureSuccessStatusCode();
        if (before == await OfflineRevision(phone, otherDay))
            throw new Exception("A location report also invalidates saved copies after erasure on a different day.");
        var retained = (await phone.GetFromJsonAsync<LocationTimelineDay>("/api/mobile/v1/" + path + "2011-06-05"))!;
        if (retained.TripMatches!.Count != 0 || !retained.PhoneActivity.Any(row => row.Id == trip.Id))
            throw new Exception("Erasing one source removes the group while preserving the other trip.");
        var estimatedDuration = (await owner.GetFromJsonAsync<TravelSummaryReport>(durationPath))!;
        if (estimatedDuration.Days.Any(day => day.Modes.GetValueOrDefault("CYCLING") != new TravelDuration(300_000, 300_000)))
            throw new Exception("Removing the import leaves the estimated phone duration on both calendar days.");
        Console.WriteLine("OK matching Google and phone trips across midnight, independent sources and ambiguity checks");
    }

    static async Task CheckTravelSummary(HttpClient owner, HttpClient phone)
    {
        static long At(string time) => DateTimeOffset.Parse(time).ToUnixTimeMilliseconds();
        async Task Add(string mode, string start, string end)
        {
            var input = new ManualTripEdit(Guid.NewGuid(), "Fixture travel duration", At(start), At(end),
                52.1, 5.2, 52.15, 5.3, mode);
            (await owner.PostAsJsonAsync("location-history/manual-trips", input)).EnsureSuccessStatusCode();
        }
        await Add("WALKING", "2018-03-24T22:30:00Z", "2018-03-25T02:30:00Z");
        await Add("WALKING", "2018-03-25T00:00:00Z", "2018-03-25T01:15:00Z");
        await Add("IN_BUS", "2018-03-25T01:30:00Z", "2018-03-25T02:00:00Z");
        await Add("CYCLING", "2018-03-26T08:00:00Z", "2018-03-26T09:00:00Z");
        const string reportPath = "location-history/travel-summary?from=2018-03-23&to=2018-03-26";
        var report = (await owner.GetFromJsonAsync<TravelSummaryReport>(reportPath))!;
        using var shared = await phone.GetAsync("/api/mobile/v1/" + reportPath);
        var mobileBody = await shared.Content.ReadAsStringAsync();
        if (report.Days.Count != 4 || report.Days[0].HasLocationData || report.Days[0].Modes.Count != 0 ||
            report.Days[1].Modes.GetValueOrDefault("WALKING") != new TravelDuration(30 * 60_000, 0) ||
            report.Days[2].Modes.GetValueOrDefault("WALKING") != new TravelDuration(180 * 60_000, 0) ||
            report.Days[2].Modes.GetValueOrDefault("UNKNOWN") != new TravelDuration(30 * 60_000, 0) ||
            report.Days[2].Modes.ContainsKey("IN_BUS") || report.Weekend.ClassifiedDays != 2 ||
            report.Weekend.DurationByModeMs.GetValueOrDefault("WALKING") != 210 * 60_000 ||
            report.Weekdays.ClassifiedDays != 1 || report.Weekdays.DurationByModeMs.ContainsKey("WALKING") ||
            shared.Headers.CacheControl?.NoStore != true || mobileBody != await owner.GetStringAsync(reportPath) ||
            mobileBody.Contains("latitude", StringComparison.OrdinalIgnoreCase) || mobileBody.Contains("Fixture") ||
            (await owner.GetAsync("location-history/travel-summary?from=2018-03-01&to=2018-04-01")).StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("Private travel reports use elapsed time at DST, union overlaps, distinguish empty days and compare classified days.");
        var removed = new DateOnly(2018, 3, 25);
        (await owner.PostAsJsonAsync("routes/erase", new RoutePeriod(removed, removed))).EnsureSuccessStatusCode();
        var after = (await owner.GetFromJsonAsync<TravelSummaryReport>(reportPath))!;
        if (!after.Days[2].Erased || after.Days[2].Modes.Count != 0 || after.Weekend.ClassifiedDays != 0)
            throw new Exception("Erased travel and its previously overlapping interval cannot contribute to the comparison.");
        Console.WriteLine("OK travel duration over DST, same-mode overlaps, conflicts, weekday coverage, private access and erasure");
    }

    static async Task ImportTimeline(HttpClient owner, string imported)
    {
        static ByteArrayContent TimelineFile(string json)
        {
            var file = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(json));
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            return file;
        }
        using var importPreview = await owner.PostAsync("location-history/google/preview", TimelineFile(imported));
        importPreview.EnsureSuccessStatusCode();
        var digest = (await importPreview.Content.ReadFromJsonAsync<JsonElement>()).String("digest");
        using var import = new HttpRequestMessage(HttpMethod.Post, "location-history/google/import")
        {
            Content = TimelineFile(imported),
        };
        import.Headers.IfMatch.ParseAdd($"\"{digest}\"");
        (await owner.SendAsync(import)).EnsureSuccessStatusCode();
    }

    static async Task CheckActivity(HttpClient owner, HttpClient phone, Func<RouteBatch, Task<JsonElement>> send,
        string key, string writePermission, string correctionPermission)
    {
        const string day = "2026-04-05";
        const string reportPath = "location-history/day?day=";
        var midnight = DateTimeOffset.Parse("2026-04-04T22:00:00Z").ToUnixTimeMilliseconds();
        long At(int minutes) => midnight + minutes * 60_000L;
        var session = Guid.NewGuid();
        RouteSample Point(int minute, double latitude, bool gap = false, float accuracy = 4, bool mock = false) =>
            new(Guid.NewGuid(), session, At(minute), At(minute) + 10, (minute + 30) * 60_000_000_000L,
                latitude, 5, accuracy, "fixture", true, "STATIONARY", 360, gap, "Europe/Amsterdam", mock);

        var samples = new[]
        {
            Point(-12, 52) with { Zone = "Europe/London" }, Point(-6, 52.0001), Point(1, 52.0001), Point(2, 52.004),
            Point(4, 52.009), Point(10, 52.0091), Point(16, 52.0091),
            Point(20, 52.017, gap: true), Point(26, 52.017, accuracy: 85), Point(32, 52.017, mock: true),
        };
        var batch = new RouteBatch(Guid.NewGuid(), key, samples);
        await send(batch);
        var report = (await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + day))!;
        var activities = report.PhoneActivity;
        if (report.Phone.Count != 8 || activities.Select(item => item.Kind).ToArray() is not ["stop", "trip", "stop", "gap"])
            throw new Exception("Two unnamed stops and a trip remain visible beside a track gap and the eight raw day points.");
        var first = activities[0];
        var second = activities[2];
        var trip = activities[1];
        var gap = activities[3];
        if (first.StartMs != At(-12) || first.EndMs != At(1) || first.DepartureBeforeMs != At(2) ||
            second.ArrivalAfterMs != At(2) || second.StartMs != At(4) || second.EndMs != At(16) ||
            second.DepartureBeforeMs is not null || trip.Path.Count != 3 || trip.DistanceMeters is not > 500 ||
            gap.StartMs != At(16) || gap.EndMs != At(20) || gap.Path.Count != 0 || gap.TravelEstimate != null)
            throw new Exception("Only continuous accurate samples should support a location or time estimate.");
        if (first.StartOffsetMinutes != 60 || first.EndOffsetMinutes != 120 ||
            trip.StartOffsetMinutes != 120 || trip.EndOffsetMinutes != 120 || gap.StartOffsetMinutes != null)
            throw new Exception("The actual device offsets travel with interval endpoints and do not invent evidence for gaps.");
        if (trip.TravelEstimate is not { Mode: "CYCLING", Mixed: false, Version: 1, Legs: [{ Mode: "CYCLING" }] })
            throw new Exception("The cycling estimate requires continuous, unambiguous displacement.");
        var previousDay = (await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + "2026-04-04"))!;
        if (previousDay.PhoneActivity.Single().Id != first.Id || previousDay.Phone.Count != 2)
            throw new Exception("The same overnight stay is visible on both calendar days with the adjacent fixes as context.");
        var mobile = (await phone.GetFromJsonAsync<LocationTimelineDay>("/api/mobile/v1/" + reportPath + day))!;
        if (JsonSerializer.Serialize(mobile.PhoneActivity) != JsonSerializer.Serialize(activities))
            throw new Exception("Web and authorized Android receive identical derived intervals and geometry.");
        await ImportTimeline(owner, """
            {"semanticSegments":[{"startTime":"2026-04-04T21:40:00Z","endTime":"2026-04-04T22:04:00Z",
            "visit":{"topCandidate":{"name":"Fixture overnight Google visit","placeLocation":{"latLng":"52°, 5°"}}}}]}
            """);
        var overlap = (await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + day))!;
        var googleVisit = overlap.Google.Single(row => row.PlaceName == "Fixture overnight Google visit");
        var pairing = new LocationVisitMatch(googleVisit.Id, first.Id);
        var mobileOverlap = (await phone.GetFromJsonAsync<LocationTimelineDay>("/api/mobile/v1/" + reportPath + day))!;
        var earlierOverlap = (await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + "2026-04-04"))!;
        if (overlap.VisitMatches!.Single() != pairing || mobileOverlap.VisitMatches!.Single() != pairing
            || earlierOverlap.VisitMatches!.Single() != pairing)
            throw new Exception("Both clients must pair the same two independent sources on either side of midnight.");
        if (LocationVisitMatch.Find([googleVisit, googleVisit with { Id = "another-visit" }], activities).Count != 0
            || LocationVisitMatch.Find([googleVisit], [first, first with { Id = "another-stop" }]).Count != 0
            || LocationVisitMatch.Find([googleVisit], [first with { EndMs = At(-8) }]).Count != 0
            || LocationVisitMatch.Find([googleVisit], [first with { Path = [new(52.01, 5)] }]).Count != 0)
            throw new Exception("Competing candidates, short overlaps and distant pins must leave visits separate.");
        using var eraseImported = new HttpRequestMessage(HttpMethod.Delete, "location-history/google/records/" + googleVisit.Id);
        eraseImported.Headers.IfMatch.ParseAdd($"\"{googleVisit.Id}\"");
        (await owner.SendAsync(eraseImported)).EnsureSuccessStatusCode();
        var remaining = (await phone.GetFromJsonAsync<LocationTimelineDay>("/api/mobile/v1/" + reportPath + day))!;
        if (remaining.VisitMatches!.Count != 0 || !remaining.PhoneActivity.Any(item => item.Id == first.Id))
            throw new Exception("Erasing the imported visit must remove the pairing while keeping the independent phone stop.");
        await send(batch);
        var replay = (await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + day))!;
        if (!replay.PhoneActivity.Select(item => item.Id).SequenceEqual(activities.Select(item => item.Id)))
            throw new Exception("The same uploaded fixes keep the same activity identities.");
        var shiftedSession = Guid.NewGuid();
        var clockShift = new[]
        {
            Point(60, 52) with { SessionId = shiftedSession },
            Point(66, 52) with { SessionId = shiftedSession, ElapsedNanos = Point(60, 52).ElapsedNanos + 1_000_000_000 },
        };
        await send(batch with { RequestId = Guid.NewGuid(), Points = clockShift });
        var shifted = (await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + day))!;
        if (shifted.PhoneActivity.Single(item => item.StartMs >= At(60)).Kind != "gap")
            throw new Exception("A wall-clock jump cannot turn nearby fixes into a multi-minute stay.");
        const string names = "location-history/visit-name";
        const string search = "location-history/search";
        var edit = new VisitNameEdit(new(2026, 4, 5), first.Id, "Fixture custom stop", null);
        if ((await phone.PostAsJsonAsync("/api/mobile/v1/" + names, edit)).StatusCode != HttpStatusCode.Forbidden)
            throw new Exception("Read access alone cannot edit a visit.");
        var saved = await owner.PostAsJsonAsync(names, edit);
        saved.EnsureSuccessStatusCode();
        var name = (await saved.Content.ReadFromJsonAsync<VisitName>())!;
        await send(batch with { RequestId = Guid.NewGuid(), Points = [Point(-18, 52.0001)] });
        var backfilled = (await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + day))!;
        var named = backfilled.PhoneActivity.Single(item => item.VisitName?.Id == name.Id);
        if (named.Id == first.Id || named.VisitName != name || named.StartMs != At(-18))
            throw new Exception("A name follows its retained fix when a backfill changes the start and identity of the estimated stop.");
        edit = edit with { VisitId = named.Id, Name = "Fixture renamed stop" };
        if ((await owner.PostAsJsonAsync(names, edit)).StatusCode != HttpStatusCode.Conflict)
            throw new Exception("An outdated rename cannot overwrite the current name.");
        (await owner.PutAsJsonAsync(writePermission, new LocationHistoryAccess(true))).EnsureSuccessStatusCode();
        var mobileEdit = await phone.PostAsJsonAsync("/api/mobile/v1/" + names, edit with { Revision = name.Revision });
        mobileEdit.EnsureSuccessStatusCode();
        var query = new LocationSearchQuery("Fixture renamed", IncludePhoneNames: true);
        async Task<LocationSearchPage> Search(HttpClient client, string path, LocationSearchQuery criteria)
        {
            using var response = await client.PostAsJsonAsync(path, criteria);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<LocationSearchPage>())!;
        }
        var hits = (await Search(phone, "/api/mobile/v1/" + search, query)).Visits;
        if (hits.Single().Id != name.Id || (await Search(owner, search, query with { IncludePhoneNames = false })).Visits.Count != 0)
            throw new Exception("Named phone visits are searchable by their stable identifier and compatible with older clients.");
        var renamed = (await mobileEdit.Content.ReadFromJsonAsync<VisitName>())!;
        var timing = new VisitTimeEdit(new(2026, 4, 5), named.Id, At(1450), At(1460), renamed.Revision);
        const string mobileTime = "/api/mobile/v1/location-history/visit-time";
        const string mobilePosition = "/api/mobile/v1/location-history/visit-position";
        const string mobileMode = "/api/mobile/v1/location-history/trip-mode";
        using (var blocked = await phone.PostAsJsonAsync(mobileTime, timing))
            if (blocked.StatusCode != HttpStatusCode.Forbidden)
                throw new Exception("A phone with name write access cannot edit visit times.");
        var pin = new VisitPositionEdit(timing.Day, named.Id, 52.003, 5.006, renamed.Revision);
        using (var blocked = await phone.PostAsJsonAsync(mobilePosition, pin))
            if (blocked.StatusCode != HttpStatusCode.Forbidden)
                throw new Exception("A phone with name write access cannot edit a visit position.");
        (await owner.PutAsJsonAsync(correctionPermission, new LocationHistoryAccess(true))).EnsureSuccessStatusCode();
        using var located = await phone.PostAsJsonAsync(mobilePosition, pin);
        located.EnsureSuccessStatusCode();
        var marker = (await located.Content.ReadFromJsonAsync<VisitName>())!;
        (await phone.PostAsJsonAsync(mobileTime, timing with { Revision = marker.Revision })).EnsureSuccessStatusCode();
        var old = (await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + day))!;
        var movedDay = (await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + "2026-04-06&visit=" + name.Id))!;
        var moved = (await Search(phone, "/api/mobile/v1/" + search, query)).Visits.Single();
        if (old.PhoneActivity.Any(item => item.VisitName?.Id == name.Id) ||
            movedDay.PhoneActivity.Single().VisitName is not { Position: { Latitude: 52.003, Longitude: 5.006 } } correctedVisit ||
            correctedVisit.ArrivalMs != At(1450) || movedDay.PhoneActivity.Single().Path.Single().Latitude == 52.003 ||
            moved.Day != new DateOnly(2026, 4, 6) || moved.StartMs != At(1450))
            throw new Exception("Correcting an arrival moves the same phone visit to the correct day and updates search.");
        var month = (await phone.GetFromJsonAsync<LocationCalendarMonth>("/api/mobile/v1/location-history/month?month=2026-04-01"))!;
        if (month.Days[4] is not { Day: 5, Phone: true } || month.Days[5] is not { Day: 6, Phone: true })
            throw new Exception("The calendar finds both retained GPS evidence and a visit moved onto a day without a GPS fix.");
        if (movedDay.Hours is not { Count: 24 } movedHours || !movedHours[0].Phone || movedHours.Skip(1).Any(hour => hour.Phone))
            throw new Exception("A corrected phone visit marks its effective hour even when the new day has no retained fix.");
        var neighboring = (await phone.GetFromJsonAsync<LocationTimelineDay>("/api/mobile/v1/" + reportPath + day))!.Navigation;
        if (neighboring != new LocationDayNavigation(new(2026, 4, 4), new(2026, 4, 6)))
            throw new Exception("Mobile navigation finds recorded points and a corrected visit on a day without a GPS fix.");
        var modeEdit = new TripModeEdit(new(2026, 4, 5), trip.Id, "IN_TRAIN", null);
        using (var invalid = await phone.PostAsJsonAsync(mobileMode, modeEdit with { Mode = "other" }))
            if (invalid.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Trip corrections use a bounded mode catalog.");
        using var saveMode = await phone.PostAsJsonAsync(mobileMode, modeEdit);
        saveMode.EnsureSuccessStatusCode();
        var mode = (await saveMode.Content.ReadFromJsonAsync<TripMode>())!;
        await send(batch with { RequestId = Guid.NewGuid(), Points = [Point(3, 52.006)] });
        var afterMode = (await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + day))!
            .PhoneActivity.Single(item => item.Kind == "trip");
        if (afterMode.TripMode != mode || afterMode.Path.Count != 4 || afterMode.TravelEstimate?.Mode != "CYCLING")
            throw new Exception("A trip correction and its separate estimate must survive a later upload of route points.");
        (await phone.PostAsJsonAsync(mobileMode, modeEdit with { TripId = afterMode.Id, Mode = null, Revision = mode.Revision }))
            .EnsureSuccessStatusCode();
        var resetMode = (await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + day))!
            .PhoneActivity.Single(item => item.Kind == "trip");
        if (resetMode.TripMode?.Mode != null || resetMode.TravelEstimate?.Mode != "CYCLING")
            throw new Exception("Resetting a manual mode exposes the original estimate again.");
        (await owner.PostAsJsonAsync("routes/erase", new RoutePeriod(new(2026, 4, 5), new(2026, 4, 5)))).EnsureSuccessStatusCode();
        var erased = (await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + day))!;
        if (erased.PhoneActivity.Count != 0 || erased.Phone.Count != 0 || (await Search(owner, search, query)).Visits.Count != 0)
            throw new Exception("Erasing an overlapping day removes the label even if its anchor on the previous day survives.");
        if ((await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + "2026-04-06"))!.PhoneActivity.Count != 0)
            throw new Exception("The corrected date cannot disclose a visit whose source day was erased.");
        var erasedMonth = (await owner.GetFromJsonAsync<LocationCalendarMonth>("location-history/month?month=2026-04-01"))!;
        if (erasedMonth.Days[4] is not { Phone: false, Erased: true } || erasedMonth.Days[5].Phone)
            throw new Exception("Month availability resolves a moved visit against the erased source without retaining a marker.");
        var retained = (await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + "2026-04-04"))!.PhoneActivity.Single(row => row.Kind == "stop");
        const string knownPlace = "Fixture retained phone name";
        (await owner.PostAsJsonAsync(names, new VisitNameEdit(new(2026, 4, 4), retained.Id,
            knownPlace, null, ReuseName: true))).EnsureSuccessStatusCode();

        async Task RecordStay(int minutes, double lat, float accuracy = 4)
        {
            var separate = Guid.NewGuid();
            await send(batch with { RequestId = Guid.NewGuid(), Points =
                [Point(minutes, lat, accuracy: accuracy) with { SessionId = separate },
                 Point(minutes + 6, lat, accuracy: accuracy) with { SessionId = separate }] });
        }

        await RecordStay(3 * 1440 + 600, 52.0001);
        await RecordStay(3 * 1440 + 660, 52.0008, 24);
        const string recurring = "2026-04-08";
        var recurringDay = new DateOnly(2026, 4, 8);
        var recognized = (await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + recurring))!;
        if (recognized.PhoneActivity.Count != 2 || recognized.PhoneActivity[0].ReusedName != knownPlace ||
            recognized.PhoneActivity[0].VisitName != null || recognized.PhoneActivity[1].ReusedName != null)
            throw new Exception("Only a supported return visit inherits its saved place name. An uncertain boundary stays unnamed.");
        var recognizedMobile = (await phone.GetFromJsonAsync<LocationTimelineDay>("/api/mobile/v1/" + reportPath + recurring))!;
        if (recognizedMobile.PhoneActivity[0].ReusedName != knownPlace)
            throw new Exception("Paired Android and web display the same recognized place.");
        var recognizedQuery = new LocationSearchQuery(knownPlace, recurringDay, recurringDay, IncludePhoneNames: true);
        var match = (await Search(phone, "/api/mobile/v1/" + search, recognizedQuery)).Visits.Single();
        if (match.Id != recognized.PhoneActivity[0].Id ||
            !(await owner.GetAsync(reportPath + recurring + "&visit=" + match.Id)).IsSuccessStatusCode)
            throw new Exception("Recognized phone visits must be searchable and openable in the shared timeline.");
        var recognizedPosition = recognized.PhoneActivity[0].Path.Single();
        var areaQuery = new LocationSearchQuery(From: recurringDay, To: recurringDay,
            Near: new(recognizedPosition.Latitude, recognizedPosition.Longitude));
        var vicinity = (await Search(phone, "/api/mobile/v1/" + search, areaQuery)).Visits;
        if (vicinity.Count != 2 || vicinity[0].Id != recognized.PhoneActivity[1].Id || vicinity[0].Name != null ||
            vicinity[1].Id != match.Id || vicinity[1].Name != knownPlace)
            throw new Exception("Map search finds unnamed phone stops within the circle and preserves available visit names.");
        await RecordStay(3 * 1440 + 720, 52.003);
        var wider = await Search(owner, search, areaQuery with { Near = areaQuery.Near! with { RadiusMeters = 500 } });
        if (wider.Visits.Count != 3 || wider.Visits[0].Name != null || wider.Visits[1].Id != vicinity[0].Id || wider.Visits[2].Id != match.Id)
            throw new Exception("Widening the map radius also finds farther estimated phone visits in chronological order.");
        var originalRule = (await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + "2026-04-04"))!
            .PhoneActivity.Single(row => row.Kind == "stop").VisitName!;
        var ruleEdit = new VisitNameEdit(new(2026, 4, 4), retained.Id, knownPlace, originalRule.Revision, true, 500);
        using var updatedRule = await phone.PostAsJsonAsync("/api/mobile/v1/" + names, ruleEdit);
        var rule = (await updatedRule.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<VisitName>())!;
        var recognizedWithRadius = (await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + recurring))!;
        if (rule.RadiusMeters != 500 || recognizedWithRadius.PhoneActivity.Count(stop => stop.ReusedName == knownPlace) != 3 ||
            (await Search(owner, search, recognizedQuery)).Visits.Count != 3)
            throw new Exception("A phone can widen the rule and both recognition and name search cover the additional stops.");
        using var resetRule = await owner.PostAsJsonAsync(names, ruleEdit with { Revision = rule.Revision, RadiusMeters = 100 });
        resetRule.EnsureSuccessStatusCode();

        await RecordStay(2 * 1440 + 600, 52.0005);
        var competingDay = new DateOnly(2026, 4, 7);
        var competing = (await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + "2026-04-07"))!.PhoneActivity.Single();
        var competingEdit = new VisitNameEdit(competingDay, competing.Id, "Fixture competing place", null, true);
        (await phone.PostAsJsonAsync("/api/mobile/v1/" + names, competingEdit)).EnsureSuccessStatusCode();
        if ((await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + recurring))!.PhoneActivity.Any(stop => stop.ReusedName != null)
            || (await Search(owner, search, recognizedQuery)).Visits.Count != 0)
            throw new Exception("Overlapping places with different names must not label a visit or show it in search.");
        (await owner.PostAsJsonAsync("routes/erase", new RoutePeriod(competingDay, competingDay))).EnsureSuccessStatusCode();
        if ((await Search(owner, search, recognizedQuery)).Visits.Single().Id != match.Id)
            throw new Exception("Erasing an anchor also removes its competing reusable place.");

        var overrideEdit = new VisitNameEdit(recurringDay, match.Id, "Fixture named for this visit", null);
        using var overrideResponse = await owner.PostAsJsonAsync(names, overrideEdit);
        overrideResponse.EnsureSuccessStatusCode();
        if ((await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + recurring))!.PhoneActivity[0] is not
            { ReusedName: null, VisitName.Name: "Fixture named for this visit" })
            throw new Exception("An explicit visit name takes precedence over recognition.");
        var singleVisit = (await overrideResponse.Content.ReadFromJsonAsync<VisitName>())!;
        (await owner.PostAsJsonAsync(names, overrideEdit with { Name = null, Revision = singleVisit.Revision })).EnsureSuccessStatusCode();
        if ((await Search(owner, search, recognizedQuery)).Visits.Single().Id != match.Id)
            throw new Exception("Resetting an explicit override restores recognition.");

        var unfiltered = new LocationSearchQuery(knownPlace, IncludePhoneNames: true);
        var candidateFixes = Enumerable.Range(40, 26).Select(offset =>
            Point(offset * 1440 + 600, 52.0001) with { SessionId = Guid.NewGuid() }).ToArray();
        await send(batch with { RequestId = Guid.NewGuid(), Points = candidateFixes });
        var allNear = areaQuery with { From = null, To = null };
        var nearPage = await Search(owner, search, allNear);
        if (nearPage.Visits.Count != 0 || nearPage.NextCursor == null)
            throw new Exception("Single nearby fixes are not visits and an incomplete search must offer a continuation.");
        using (var mismatch = await owner.PostAsJsonAsync(search, allNear with
            { Near = new(recognizedPosition.Latitude + 0.0001, recognizedPosition.Longitude), Cursor = nearPage.NextCursor }))
            if (mismatch.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("A map cursor is bound to the selected coordinates.");
        using (var mismatch = await owner.PostAsJsonAsync(search, allNear with
            { Near = areaQuery.Near! with { RadiusMeters = 500 }, Cursor = nearPage.NextCursor }))
            if (mismatch.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("A map cursor cannot be reused with a wider radius.");
        if ((await Search(phone, "/api/mobile/v1/" + search, allNear with
            { Near = areaQuery.Near! with { RadiusMeters = 100 }, Cursor = nearPage.NextCursor })).Visits.Count < 2)
            throw new Exception("Continuing a map search must include older phone stops.");
        var scan = await Search(owner, search, unfiltered);
        if (scan.Visits.Count != 0 || scan.NextCursor == null)
            throw new Exception("An empty page of nearby single fixes allows continuing to older visits without dates.");
        var legacy = await Search(phone, "/api/mobile/v1/" + search, unfiltered);
        if (legacy.Visits.Single().Day != new DateOnly(2026, 4, 4) || legacy.NextCursor != null)
            throw new Exception("An older Android client can still see the named seed when the modern scan starts on an empty page.");
        const string mobileFullSearch = "/api/mobile/v1/" + search + "?fullHistory=true";
        var older = await Search(phone, mobileFullSearch, unfiltered with { Cursor = scan.NextCursor });
        if (older.Visits.Select(visit => visit.Day).ToArray() is not [var returnDay, var seedDay] ||
            returnDay != recurringDay || seedDay != new DateOnly(2026, 4, 4) || older.NextCursor != null || older.Visits[0].Id != match.Id)
            throw new Exception("A private continuation can find both a recognized return and its named seed across a longer history.");
        using (var mismatched = await owner.PostAsJsonAsync(search, unfiltered with { Cursor = scan.NextCursor, Term = "changed" }))
            if (mismatched.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("A continuation cannot be used with a different search term.");

        var ends = candidateFixes.Select(fix => fix with
        {
            Id = Guid.NewGuid(), ObservedAt = fix.ObservedAt + 360_000, ReceivedAt = fix.ReceivedAt + 360_000,
            ElapsedNanos = fix.ElapsedNanos + 360_000_000_000,
        }).ToList();
        var latest = candidateFixes[^1];
        var additionalSession = Guid.NewGuid();
        ends.AddRange(new[] { latest, ends[^1] }.Select(fix => fix with
        {
            Id = Guid.NewGuid(), SessionId = additionalSession, ObservedAt = fix.ObservedAt + 3_600_000,
            ReceivedAt = fix.ReceivedAt + 3_600_000, ElapsedNanos = fix.ElapsedNanos + 3_600_000_000_000,
        }));
        await send(batch with { RequestId = Guid.NewGuid(), Points = ends.ToArray() });
        var importBytes = JsonSerializer.SerializeToUtf8Bytes(new { semanticSegments = new[] { new
        {
            startTime = DateTimeOffset.FromUnixTimeMilliseconds(latest.ObservedAt),
            endTime = DateTimeOffset.FromUnixTimeMilliseconds(latest.ObservedAt + 300_000),
            visit = new { topCandidate = new { name = knownPlace } },
        } } });
        var preview = await GoogleTimelineDeviceChecks.Upload(owner, "preview", importBytes);
        await GoogleTimelineDeviceChecks.Upload(owner, "import", importBytes, preview.Digest);
        var page = await Search(owner, search, unfiltered);
        if (page.Visits.Count != 25 || page.NextCursor == null || page.Visits[1].StartMs != page.Visits[2].StartMs ||
            !LocationSearch.IsPhoneStopId(page.Visits[1].Id) || !LocationSearch.IsVisitId(page.Visits[2].Id))
            throw new Exception("Recognized phone visits and imports share a stable order even at the same time.");
        var all = page.Visits.ToList();
        for (var i = 0; i < 4 && page.NextCursor != null; i++)
        {
            page = await Search(phone, mobileFullSearch, unfiltered with { Cursor = page.NextCursor });
            all.AddRange(page.Visits);
        }
        if (page.NextCursor != null || all.Count != 30 || all.DistinctBy(visit => visit.Id).Count() != all.Count ||
            !all.SequenceEqual(all.OrderByDescending(visit => visit.StartMs).ThenByDescending(visit => visit.Id, StringComparer.Ordinal)))
            throw new Exception("Long-range pages return every visit exactly once, in descending time and identifier order.");
        var deletedDay = all[0].Day;
        (await owner.PostAsJsonAsync("routes/erase", new RoutePeriod(deletedDay, deletedDay))).EnsureSuccessStatusCode();
        var afterDelete = await Search(owner, search, unfiltered with { From = deletedDay, To = deletedDay });
        if (afterDelete.Visits.Count != 0 || afterDelete.NextCursor != null)
            throw new Exception("Erasure removes both imported and recognized visits from the search results.");
        Console.WriteLine("OK reusable place names support long-range search, partial and mixed pages, uncertain boundaries, overrides and erasures");
    }

    internal static void CheckTravelEvidence()
    {
        var device = Guid.NewGuid();
        var session = Guid.NewGuid();
        var samples = new (int Seconds, double Latitude)[]
        {
            (0, 52), (90, 52.001), (150, 52.004), (210, 52.014),
            (400, 52.024), (460, 52.02518), (490, 52.125),
        };
        var points = samples.Select(sample => new PhoneLocationPoint(Guid.NewGuid(), device, session,
            1_000_000 + sample.Seconds * 1000L, sample.Latitude, 5, 4, false, false,
            1_000_000 + sample.Seconds * 1_000_000_000L)).ToList();
        var estimate = LocationTravelEstimate.From(points, 0, points.Count - 1);
        if (estimate is not { Version: 1, Mode: null, Mixed: true, Truncated: false } ||
            estimate.Legs.Select(leg => leg.Mode).ToArray() is not ["WALKING", "CYCLING", "VEHICLE", null] ||
            estimate.Legs[^1].StartMs != points[3].ObservedAt || estimate.Legs[^1].EndMs != points[^1].ObservedAt)
            throw new Exception("Mixed travel preserves supported legs and leaves long, borderline or implausible edges unknown.");
        var partial = LocationTravelEstimate.From(points, 2, 4);
        if (partial is not { Mode: null, Mixed: false, Legs: [{ Mode: "VEHICLE" }, { Mode: null }] })
            throw new Exception("A known portion must not classify the full trip over an unknown edge.");
        Console.WriteLine("OK versioned route mode estimates preserve mixed travel, accuracy bounds and unknown edges");
    }
}
