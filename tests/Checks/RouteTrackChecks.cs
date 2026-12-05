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
        const string mobileMonth = "/api/mobile/v1/location-history/month?month=2026-03-01";
        var permission = $"mobile-devices/{deviceId}/location-history";
        Check((await owner.GetAsync(mobileDay)).StatusCode == HttpStatusCode.Unauthorized
            && (await phone.GetAsync(mobileDay)).StatusCode == HttpStatusCode.Forbidden
            && (await phone.GetAsync(mobileMonth)).StatusCode == HttpStatusCode.Forbidden,
            "Location history requires an explicit read grant in addition to mobile pairing.");
        const string search = "/api/mobile/v1/location-history/search";
        var searchQuery = new LocationSearchQuery("Fixture");
        Check((await owner.PostAsJsonAsync(search, searchQuery)).StatusCode == HttpStatusCode.Unauthorized
            && (await phone.PostAsJsonAsync(search, searchQuery)).StatusCode == HttpStatusCode.Forbidden,
            "The same location read grant controls place search.");
        using (var attempt = new HttpRequestMessage(HttpMethod.Put, permission) { Content = JsonContent.Create(new LocationHistoryAccess(true)) })
            Check((await phone.SendAsync(attempt)).StatusCode == HttpStatusCode.Unauthorized,
                "A paired phone cannot grant itself access to personal location history.");
        (await owner.PutAsJsonAsync(permission, new LocationHistoryAccess(true))).EnsureSuccessStatusCode();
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
                && shared.Zone == timeline.Zone && shared.Phone.SequenceEqual(timeline.Phone),
                "An enabled phone reads the same private time and location data as the web timeline.");
        }
        var writePermission = $"mobile-devices/{deviceId}/location-name-edit";
        var correctionPermission = $"mobile-devices/{deviceId}/location-correction-edit";
        await CheckActivity(owner, phone, Send, batch.InstallationKey, writePermission, correctionPermission);
        (await owner.PutAsJsonAsync(permission, new LocationHistoryAccess(false))).EnsureSuccessStatusCode();
        Check((await phone.GetAsync(mobileDay)).StatusCode == HttpStatusCode.Forbidden,
            "Revoking a phone's location access blocks further reads immediately.");
        Check((await phone.GetAsync(mobileMonth)).StatusCode == HttpStatusCode.Forbidden,
            "Revoked devices cannot read location availability by month.");
        Check((await phone.PostAsJsonAsync(search, searchQuery)).StatusCode == HttpStatusCode.Forbidden,
            "Revoked devices cannot find location information through search.");
        (await owner.PutAsJsonAsync(permission, new LocationHistoryAccess(true))).EnsureSuccessStatusCode();
        var reenabled = (await phone.GetFromJsonAsync<LocationTimelineDay>(mobileDay))!;
        Check(!reenabled.CanEditVisitNames && !reenabled.CanEditLocationCorrections,
            "Revoking location reads also clears the separate write grants.");
        (await owner.PutAsJsonAsync(permission, new LocationHistoryAccess(false))).EnsureSuccessStatusCode();
        var period = new RoutePeriod(new(2026,3,29), new(2026,3,29));
        async Task Erase() => (await owner.PostAsJsonAsync("routes/erase", period)).EnsureSuccessStatusCode();
        await Task.WhenAll(Send(batch), Erase());
        Check((await owner.GetFromJsonAsync<LocationTimelineDay>(mapDay))!.Phone.Count == 0,
            "Erased fixes disappear from the location map.");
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
            Point(-12, 52), Point(-6, 52.0001), Point(1, 52.0001), Point(2, 52.004),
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
        if (trip.TravelEstimate is not { Mode: "CYCLING", Mixed: false, Version: 1, Legs: [{ Mode: "CYCLING" }] })
            throw new Exception("The cycling estimate requires continuous, unambiguous displacement.");
        var previousDay = (await owner.GetFromJsonAsync<LocationTimelineDay>(reportPath + "2026-04-04"))!;
        if (previousDay.PhoneActivity.Single().Id != first.Id || previousDay.Phone.Count != 2)
            throw new Exception("The same overnight stay is visible on both calendar days with the adjacent fixes as context.");
        var mobile = (await phone.GetFromJsonAsync<LocationTimelineDay>("/api/mobile/v1/" + reportPath + day))!;
        if (JsonSerializer.Serialize(mobile.PhoneActivity) != JsonSerializer.Serialize(activities))
            throw new Exception("Web and authorized Android receive identical derived intervals and geometry.");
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
        Console.WriteLine("OK reusable place names support phone returns, uncertainty, overlapping places, explicit overrides and erasures");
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
