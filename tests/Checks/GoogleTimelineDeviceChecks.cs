using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Life;
using Dapper;
using Npgsql;

static class GoogleTimelineDeviceChecks
{
    const string Sample = """
            {
              "semanticSegments": [
                {
                  "startTime":"2024-10-27T00:50:00Z", "startTimeTimezoneUtcOffsetMinutes":120,
                  "endTime":"2024-10-27T02:05:00Z", "endTimeTimezoneUtcOffsetMinutes":60,
                  "visit":{"probability":0.71,"topCandidate":{"placeId":"fixture-place",
                    "semanticType":"UNKNOWN","placeLocation":{"latLng":"51.51°, 0.13°"}}}
                },
                {
                  "startTime":"2024-10-27T03:05:00+01:00", "endTime":"2024-10-27T04:05:00+01:00",
                  "activity":{"start":{"latLng":"51.51, 0.13"},"end":{"latLng":"51.52, 0.12"},
                    "distanceMeters":"1530.3","topCandidate":{"type":"WALKING","probability":0.92}}
                },
                {
                  "startTime":"2024-10-27T03:05:00+01:00", "endTime":"2024-10-27T04:05:00+01:00",
                  "timelinePath":[
                    {"point":"geo:51.51,0.13","time":"2024-10-27T03:05:00.012+01:00"},
                    {"point":"51.52,0.12","durationMinutesOffsetFromStartTime":"15"},
                    {"point":"91,0","durationMinutesOffsetFromStartTime":"20"},
                    {"point":"51.53,0.10","durationMinutesOffsetFromStartTime":25},
                    {"point":"51.53,0.10","time":"2024-10-27T04:05:00"}
                  ]
                }
              ],
              "rawSignals":[
                {"position":{"LatLng":"51.51°, 0.13°","accuracyMeters":12,"altitudeMeters":-5,
                  "source":"WIFI","timestamp":"2024-10-27T02:50:00+02:00"}},
                {"wifiScan":{"devicesRecords":[{"mac":1234567890,"rawRssi":-45}]}}
              ]
            }
            """;

    internal static void Run()
    {
        using var sample = JsonDocument.Parse(Sample);
        var segments = sample.RootElement.GetProperty("semanticSegments");
        var visit = GoogleTimelineDeviceExport.ReadSegment(segments[0]).Visit;
        if (visit is not { PlaceId: "fixture-place", Probability: 0.71, Position.Latitude: 51.51 }
            || visit.Start.Offset != TimeSpan.FromHours(2)
            || visit.End.Offset != TimeSpan.FromHours(1)
            || visit.End - visit.Start != TimeSpan.FromMinutes(75))
            throw new Exception("A Google visit must retain source offsets across a clock change.");

        var trip = GoogleTimelineDeviceExport.ReadSegment(segments[1]);
        if (trip.Trip is not { Mode: "WALKING", DistanceMeters: 1530.3, Destination.Longitude: 0.12 }
            || trip.Path.Count != 0)
            throw new Exception("A Google activity can retain endpoints and distance without inventing a track.");

        var path = GoogleTimelineDeviceExport.ReadSegment(segments[2]);
        if (path.Skipped != 2 || path.Path.Count != 3 || !path.Path[0].GapBefore || path.Path[1].GapBefore
            || !path.Path[2].GapBefore || path.Path[0].Location.At.Millisecond != 12
            || path.Path[2].Location.At.Minute != 30)
            throw new Exception("Google path points may use relative times, exact offsets and visible gaps.");

        var signals = sample.RootElement.GetProperty("rawSignals");
        if (GoogleTimelineDeviceExport.ReadPosition(signals[0]) is not { AccuracyMeters: 12, Provider: "WIFI", AltitudeMeters: -5 }
            || GoogleTimelineDeviceExport.ReadPosition(signals[1]) != null)
            throw new Exception("Only geographic position signals belong in Lifeline's location history.");
        Console.WriteLine("OK Google Android export parses visits, trip endpoints, time offsets, path gaps and geographic signals");
    }

    const string ImportPath = "location-history/google/";
    const string RetainedDay = "2024-10-28";
    const string ErasedDay = "2024-10-27";
    const string TakeoutDay = "2017-01-21";
    const string TakeoutErasedDay = "2017-01-22";
    const string SelectiveDay = "2004-03-20";
    const string SelectiveEraseFixture = """
        {"semanticSegments":[
          {"startTime":"2004-03-20T10:00:00Z","endTime":"2004-03-20T10:30:00Z",
           "visit":{"topCandidate":{"name":"Fixture single erasure","placeLocation":{"latLng":"52°, 5°"}}}},
          {"startTime":"2004-03-20T10:00:00Z","endTime":"2004-03-20T10:30:00Z",
           "visit":{"topCandidate":{"name":"Fixture preserved variant","placeLocation":{"latLng":"52.1°, 5.1°"}}}},
          {"startTime":"2004-03-20T10:40:00Z","endTime":"2004-03-20T11:00:00Z",
           "activity":{"topCandidate":{"type":"IN_BUS"}},
           "timelinePath":[{"point":"52.1°, 5.1°","time":"2004-03-20T10:45:00Z"}]}
        ]}
        """;

    internal static async Task CheckPhoneImport(HttpClient owner, HttpClient phone, Guid deviceId, NpgsqlConnection sql)
    {
        const string path = "/api/mobile/v1/location-history/google/";
        const string date = "2001-08-20";
        var day = DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture);
        var bytes = Encoding.UTF8.GetBytes("""
            {"semanticSegments":[{"startTime":"2001-08-20T08:30:00Z","endTime":"2001-08-20T09:30:00Z","visit":{
                "topCandidate":{"name":"Fixture phone import","placeLocation":{"latLng":"52°, 5°"}}
            }}]}
            """);
        async Task<HttpStatusCode> Set(string grant, bool enabled) =>
            (await owner.PutAsJsonAsync($"mobile-devices/{deviceId}/{grant}", new LocationHistoryAccess(enabled))).StatusCode;

        async Task<HttpResponseMessage> Send(string operation, byte[] payload, string? digest = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path + operation) { Content = new ByteArrayContent(payload) };
            request.Content.Headers.ContentType = new("application/json");
            if (digest != null) request.Headers.IfMatch.ParseAdd($"\"{digest}\"");
            return await phone.SendAsync(request);
        }

        if (await Set("google-timeline-import", true) != HttpStatusCode.Conflict ||
            await Set("location-history", true) != HttpStatusCode.NoContent ||
            (await phone.GetAsync(path + "access")).StatusCode != HttpStatusCode.Forbidden ||
            (await Send("preview", bytes)).StatusCode != HttpStatusCode.Forbidden ||
            await Set("google-timeline-import", true) != HttpStatusCode.NoContent ||
            (await phone.GetAsync(path + "access")).StatusCode != HttpStatusCode.NoContent)
            throw new Exception("Google upload requires independent, explicit permission.");

        var preview = (await (await Send("preview", bytes)).EnsureSuccessStatusCode().Content
            .ReadFromJsonAsync<GoogleTimelineInventory>())!;
        if (preview is not { Visits: 1, Importable: 1 } ||
            (await Day(owner, date)).Records.Count != 0 ||
            (await Send("import", [..bytes, (byte)' '], preview.Digest)).StatusCode != HttpStatusCode.PreconditionFailed)
            throw new Exception("The paired device can preview, and can only apply the exact previewed file.");

        var upload = new PausedUpload(bytes);
        using var confirmation = new HttpRequestMessage(HttpMethod.Post, path + "import") { Content = upload };
        confirmation.Content.Headers.ContentType = new("application/json");
        confirmation.Headers.IfMatch.ParseAdd($"\"{preview.Digest}\"");
        var pending = phone.SendAsync(confirmation);
        try
        {
            await upload.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            const string staging = """
                SELECT EXISTS(SELECT FROM pg_stat_activity WHERE datname=current_database()
                    AND pid<>pg_backend_pid() AND state='idle in transaction' AND query LIKE '%google_timeline_stage%')
                """;
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!await sql.ExecuteScalarAsync<bool>(staging))
            {
                if (DateTime.UtcNow >= deadline)
                    throw new Exception("The streamed import did not reach its staging transaction.");
                await Task.Delay(50);
            }
            if (await Set("location-history", false) != HttpStatusCode.NoContent)
                throw new Exception("Reading and import permission can be revoked while a file is transferring.");
        }
        finally
        {
            upload.Continue.TrySetResult();
        }
        if ((await pending).StatusCode != HttpStatusCode.Forbidden ||
            (await Day(owner, date)).Records.Count != 0 ||
            await Set("location-history", true) != HttpStatusCode.NoContent ||
            (await phone.GetAsync(path + "access")).StatusCode != HttpStatusCode.Forbidden)
            throw new Exception("Revocation during upload prevents the write and clearing read access resets the import grant.");

        (await owner.PutAsJsonAsync($"mobile-devices/{deviceId}/google-timeline-import", new LocationHistoryAccess(true)))
            .EnsureSuccessStatusCode();
        var applied = (await (await Send("import", bytes, preview.Digest)).EnsureSuccessStatusCode().Content
            .ReadFromJsonAsync<GoogleTimelineInventory>())!;
        var repeated = (await (await Send("import", bytes, preview.Digest)).EnsureSuccessStatusCode().Content
            .ReadFromJsonAsync<GoogleTimelineInventory>())!;
        if (applied.Importable != 1 || repeated.Duplicates != 1 || (await Day(owner, date)).Records.Single().PlaceName != "Fixture phone import")
            throw new Exception("A phone confirm stores the same deduplicated record as the owner importer.");
        var savedRecord = (await Day(owner, date)).Records.Single();
        const string positionPath = "/api/mobile/v1/location-history/visit-position";
        const string mobileVisitDay = "/api/mobile/v1/location-history/day?day=" + date;
        var proposed = new VisitPositionEdit(day, savedRecord.Id, 52.0005, 5.0005, null, "Fixture suggested place");
        if (await Set("location-correction-edit", true) != HttpStatusCode.NoContent ||
            (await phone.GetFromJsonAsync<LocationTimelineDay>(mobileVisitDay))!.CanSaveVisitNameWithPosition ||
            (await phone.PostAsJsonAsync(positionPath, proposed)).StatusCode != HttpStatusCode.Forbidden ||
            await Set("location-name-edit", true) != HttpStatusCode.NoContent ||
            !(await phone.GetFromJsonAsync<LocationTimelineDay>(mobileVisitDay))!.CanSaveVisitNameWithPosition)
            throw new Exception("Applying a proposed name and position requires both phone write grants.");
        using var corrected = await phone.PostAsJsonAsync(positionPath, proposed);
        corrected.EnsureSuccessStatusCode();
        var savedCorrection = (await Day(owner, date)).Records.Single();
        if (savedCorrection is not { PlaceName: "Fixture suggested place", Latitude: 52, Longitude: 5,
            VisitName: { Position: { Latitude: 52.0005, Longitude: 5.0005 } } } ||
            (await phone.PostAsJsonAsync(positionPath, proposed)).StatusCode != HttpStatusCode.Conflict)
            throw new Exception("Confirming a place saves name and pin in one revision and preserves the original coordinates.");
        var eraseRevision = savedCorrection.VisitName.Revision.ToString();
        var erasePath = path + "records/" + savedRecord.Id;
        if (await DeleteRecord(phone, erasePath, savedRecord.Id) != HttpStatusCode.Forbidden ||
            await Set("google-timeline-erase", true) != HttpStatusCode.NoContent ||
            !(await phone.GetFromJsonAsync<LocationTimelineDay>($"/api/mobile/v1/location-history/day?day={date}"))!.CanEraseGoogleRecords ||
            await Set("location-history", false) != HttpStatusCode.NoContent ||
            await DeleteRecord(phone, erasePath, savedRecord.Id) != HttpStatusCode.Forbidden ||
            await Set("location-history", true) != HttpStatusCode.NoContent ||
            await DeleteRecord(phone, erasePath, savedRecord.Id) != HttpStatusCode.Forbidden ||
            await Set("google-timeline-erase", true) != HttpStatusCode.NoContent ||
            await DeleteRecord(phone, erasePath, eraseRevision) != HttpStatusCode.NoContent ||
            (await Day(owner, date)).Records.Count != 0)
            throw new Exception("A phone can erase only with a separate grant that is cleared by disabling reads.");
        (await owner.PostAsJsonAsync("routes/erase", new RoutePeriod(day, day))).EnsureSuccessStatusCode();
        if (await Set("location-history", false) != HttpStatusCode.NoContent)
            throw new Exception("The phone fixture's access could not be reset.");
        Console.WriteLine("OK phone Google preview, digest, deduplication and revocation during a streamed import");
    }

    sealed class PausedUpload(byte[] payload) : HttpContent
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Continue { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override bool TryComputeLength(out long length)
        {
            length = payload.Length;
            return true;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await stream.WriteAsync(payload.AsMemory(0, 10));
            await stream.FlushAsync();
            Started.TrySetResult();
            await Continue.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await stream.WriteAsync(payload.AsMemory(10));
        }
    }
    const string Locations = """
        {"locations":[
          {"latitudeE7":522000001,"longitudeE7":50000008,"accuracy":13,"altitude":-7,"velocity":2,
           "source":"GPS","timestampMs":"1484989143000"},
          {"latitudeE7":522000002,"longitudeE7":50000009,"timestamp":"2017-01-21T09:00:02.321Z"}
        ]}
        """;
    const string Semantic = """
        {"timelineObjects":[
          {"placeVisit":{"duration":{"startTimestampMs":"1484989200000","endTimestampMs":"1484992800000"},
            "location":{"latitudeE7":522000001,"longitudeE7":50000008,"name":"Fixture library","placeId":"fixture-library"},
            "visitConfidence":80}},
          {"activitySegment":{"duration":{"startTimestamp":"2017-01-21T10:00:00Z","endTimestamp":"2017-01-21T11:00:00Z"},
            "startLocation":{"latitudeE7":522000001,"longitudeE7":50000008},
            "endLocation":{"latitudeE7":523000000,"longitudeE7":51000000},"distance":1500,
            "activityType":"IN_BUS","activities":[{"activityType":"IN_BUS","probability":75}],
            "simplifiedRawPath":{"points":[{"latE7":523000000,"lngE7":51000000,"timestamp":"2017-01-21T10:58:00Z","accuracyMeters":18}]},
            "waypointPath":{"source":"INFERRED","waypoints":[{"latE7":522000001,"lngE7":50000008},
             {"latE7":523000000,"lngE7":51000000}]}}}
        ]}
        """;

    internal static async Task Seed(HttpClient api)
    {
        var archive = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(Sample.Replace(
            "\"visit\":{", "\"ignored\":\"" + new string('x', 70_000) + "\",\"visit\":{"))).ToArray();
        var preview = await Upload(api, "preview", archive);
        if (preview is not { Visits: 1, Trips: 1, PathPoints: 3, Positions: 1, Skipped: 3, Importable: 6 }
            || preview.From != new DateOnly(2024, 10, 27) || (await Day(api, ErasedDay)).Records.Count != 0)
            throw new Exception("A Google preview must parse a streamed export and leave the timeline untouched.");

        var modified = archive.Concat(" "u8.ToArray()).ToArray();
        using (var mismatch = await Send(api, "import", modified, preview.Digest))
            if (mismatch.StatusCode != HttpStatusCode.PreconditionFailed)
                throw new Exception("Only the exact bytes previewed can be imported.");
        using (var truncated = await Send(api, "preview", archive[..^7]))
            if (truncated.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("A truncated Google export must fail rather than accept its partial contents.");
        if ((await Day(api, ErasedDay)).Records.Count != 0)
            throw new Exception("A failed Google import must leave the timeline untouched.");

        var imports = await Task.WhenAll(Upload(api, "import", archive, preview.Digest), Upload(api, "import", archive, preview.Digest));
        var day = await Day(api, ErasedDay);
        if (imports.Sum(x => x.Importable) != 6 || imports.Sum(x => x.Duplicates) != 6 || day.Records.Count != 6
            || !day.Records.Any(r => r is { Kind: "visit", StartOffsetMinutes: 120, EndOffsetMinutes: 60 })
            || !day.Records.Any(r => r is { Kind: "trip", Category: "WALKING", TrackId: null })
            || day.Records.Count(r => r is { Kind: "path", GapBefore: true }) != 2
            || day.Records.Where(r => r.Kind == "path").Select(r => r.TrackId).Distinct().Count() != 2)
            throw new Exception("Concurrent imports must retain exactly six typed Google records with time and path provenance.");

        var retained = Encoding.UTF8.GetBytes("""
            {"rawSignals":[{"position":{"LatLng":"51,0","timestamp":"2024-10-28T12:00:00Z"}}]}
            """);
        var keepPreview = await Upload(api, "preview", retained);
        await Upload(api, "import", retained, keepPreview.Digest);
        Console.WriteLine("OK Google Android import streams bytes, previews without writes, rejects incomplete input and deduplicates concurrent confirmation");

        await SeedTakeout(api);
        await CheckPlaceSearch(api);
        await CheckSavedPlaces(api);
        await CheckNearbyVisits(api);
        await CheckCoverage(api);
        await CheckConflicts(api);
        var selective = Encoding.UTF8.GetBytes(SelectiveEraseFixture);
        await Upload(api, "import", selective, (await Upload(api, "preview", selective)).Digest);
        var selectiveTrip = (await Day(api, SelectiveDay)).Records.Single(row => row.Kind == "trip");
        (await api.PostAsJsonAsync("location-history/trip-mode", new TripModeEdit(new(2004, 3, 20),
            selectiveTrip.Id, "IN_TRAIN", null))).EnsureSuccessStatusCode();
        await NameVisit(api, await Day(api, ErasedDay), "Fixture private erased visit");
    }

    static async Task CheckCoverage(HttpClient api)
    {
        static object Visit(string name, string start, string end) => new
        {
            startTime = start, endTime = end,
            visit = new { topCandidate = new { name, placeLocation = new { latLng = "52°, 5°" } } },
        };
        static byte[] File(params object[] segments) => JsonSerializer.SerializeToUtf8Bytes(new { semanticSegments = segments });
        var old = Visit("Fixture overnight overlap", "2020-12-31T22:30:00Z", "2021-01-01T01:00:00Z");
        var excluded = Visit("Fixture excluded day", "2021-01-05T11:00:00Z", "2021-01-05T12:00:00Z");
        var fresh = Visit("Fixture newly imported day", "2021-01-08T11:00:00Z", "2021-01-08T12:00:00Z");
        var existing = File(old);
        var original = await Upload(api, "preview", existing);
        await Upload(api, "import", existing, original.Digest);
        var erasedDay = new DateOnly(2021, 1, 5);
        (await api.PostAsJsonAsync("routes/erase", new RoutePeriod(erasedDay, erasedDay))).EnsureSuccessStatusCode();

        var archive = File(old, excluded, fresh, fresh);
        var preview = await Upload(api, "preview", archive);
        if (preview is not { Duplicates: 2, Excluded: 1, Importable: 1, FirstImportedDay: null,
                Coverage: { RecordedDays: 4, TotalDays: 9, GapCount: 2, YearCount: 2 } coverage } ||
            !coverage.Years.SequenceEqual(new GoogleTimelineYear[] { new(2021, 3, 1, 1, 1), new(2020, 1, 0, 1, 0) }) ||
            !coverage.Gaps.SequenceEqual(new GoogleTimelineGap[]
            {
                new(new(2021, 1, 2), new(2021, 1, 4), 3),
                new(new(2021, 1, 6), new(2021, 1, 7), 2),
            }) ||
            (await Day(api, "2021-01-08")).Records.Count != 0)
            throw new Exception("Coverage merges whole local days across midnight, marks true overlap and reports file gaps.");
        var applied = await Upload(api, "import", archive, preview.Digest);
        if (applied.FirstImportedDay != new DateOnly(2021, 1, 8) ||
            (await Upload(api, "import", archive, preview.Digest)).FirstImportedDay != null)
            throw new Exception("Only the first day with newly saved records opens after confirmation.");

        var sparse = File(Enumerable.Range(1970, 70).Select(year =>
            Visit("Fixture sparse visit", $"{year}-01-01T11:00:00Z", $"{year}-01-01T12:00:00Z")).ToArray());
        var distant = (await Upload(api, "preview", sparse)).Coverage;
        if (distant is not { RecordedDays: 70, GapCount: 69, YearCount: 70 } ||
            distant.Gaps.Count != 20 || distant.Years.Count != 60 || distant.Years[^1].Year != 1980 ||
            distant.Gaps.Min(gap => gap.Days) < 364 || distant.Gaps.Count(gap => gap.Days == 365) != 17)
            throw new Exception("The coverage response remains bounded and prioritizes the longest gaps.");
        Console.WriteLine("OK Google preview coverage across New Year, existing and erased days, bounded gaps and first added day");
    }

    static async Task CheckConflicts(HttpClient api)
    {
        const string day = "2010-03-10";
        const string freshDay = "2010-03-11";
        static object Visit(string name, string date, int hour) => new
        {
            startTime = $"{date}T{hour:00}:00:00Z", endTime = $"{date}T{hour:00}:30:00Z",
            visit = new { topCandidate = new { name, placeLocation = new { latLng = "52°, 5°" } } },
        };
        static object Trip(string mode) => new
        {
            startTime = $"{day}T08:30:00Z", endTime = $"{day}T09:30:00Z",
            activity = new { distanceMeters = 15000, topCandidate = new { type = mode } },
        };
        static byte[] File(params object[] segments) => JsonSerializer.SerializeToUtf8Bytes(new { semanticSegments = segments });

        var stored = Visit("Fixture old library", day, 8);
        var seed = File(stored, Trip("IN_BUS"));
        await Upload(api, "import", seed, (await Upload(api, "preview", seed)).Digest);
        var incoming = File(stored, Visit("Fixture alternative library", day, 8), Trip("IN_TRAIN"),
            Visit("Fixture first version", day, 15), Visit("Fixture second version", day, 15),
            Visit("Fixture standalone visit", freshDay, 11));
        var preview = await Upload(api, "preview", incoming);
        if (preview is not { Conflicts: 4, Duplicates: 1, Importable: 5, ConflictSamples.Count: 4 } ||
            preview.ConflictSamples.Single(item => item.Incoming.PlaceName == "Fixture alternative library").Alternatives
                .Single() is not { Stored: true, PlaceName: "Fixture old library" } ||
            preview.ConflictSamples.Single(item => item.Kind == "trip").Alternatives.Single() is not
                { Stored: true, Category: "IN_BUS", DistanceMeters: 15000 } ||
            preview.ConflictSamples.Single(item => item.Incoming.PlaceName == "Fixture first version").Alternatives
                .Single() is not { Stored: false, PlaceName: "Fixture second version" } ||
            (await Day(api, day)).Records.Count != 2)
            throw new Exception("Conflict preview must compare actual source variants without storing them.");
        using (var invalid = await Send(api, "import?conflicts=unknown", incoming, preview.Digest))
            if (invalid.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Unknown conflict policies must be rejected.");
        var skipped = await Upload(api, "import?conflicts=skip", incoming, preview.Digest);
        if (skipped.Importable != 1 || skipped.SkippedConflicts != 4 ||
            skipped.FirstImportedDay != new DateOnly(2010, 3, 11) ||
            (await Day(api, day)).Records.Count != 2 ||
            (await Day(api, freshDay)).Records.Count != 1)
            throw new Exception("Skipping conflicts must retain originals and still save unrelated additions.");
        var kept = await Upload(api, "import?conflicts=keep", incoming, preview.Digest);
        var rows = (await Day(api, day)).Records;
        if (kept.Importable != 4 || kept.SkippedConflicts != 0 || rows.Count != 6 ||
            !rows.Any(row => row.PlaceName == "Fixture old library") ||
            !rows.Any(row => row.PlaceName == "Fixture alternative library") ||
            (await Upload(api, "import?conflicts=keep", incoming, preview.Digest)).Importable != 0)
            throw new Exception("Opting in must retain both source variants and stay idempotent on replay.");
        Console.WriteLine("OK Google conflict comparison, same-file variants, selected import policy and replay");
    }

    static async Task CheckNearbyVisits(HttpClient api)
    {
        const string search = "location-history/search";
        var date = new DateOnly(2005, 6, 18);
        object Visit(string? name, string pin, int minute) => new
        {
            startTime = $"{date:yyyy-MM-dd}T10:{minute:00}:00Z", endTime = $"{date:yyyy-MM-dd}T11:{minute:00}:00Z",
            visit = new { topCandidate = new { name, placeLocation = new { latLng = pin } } },
        };
        var file = JsonSerializer.SerializeToUtf8Bytes(new { semanticSegments = new[]
        {
            Visit(null, "0°, -179.99985°", 0), Visit("Fixture outside circle", "0.0007°, 179.9992°", 1),
            Visit("Fixture moved inside", "0°, 179°", 2), Visit("Fixture moved outside", "0°, 179.9999°", 3),
        } });
        await Upload(api, "import", file, (await Upload(api, "preview", file)).Digest);
        var rows = (await Day(api, "2005-06-18")).Records;
        foreach (var (name, longitude) in new[] { ("Fixture moved inside", 179.9998), ("Fixture moved outside", 179d) })
            (await api.PostAsJsonAsync("location-history/visit-position", new VisitPositionEdit(date,
                rows.Single(row => row.PlaceName == name).Id, 0, longitude, null))).EnsureSuccessStatusCode();
        var start = DateTimeOffset.Parse("2005-06-18T08:30:00Z").ToUnixTimeMilliseconds();
        var visit = new ManualVisitEdit(Guid.NewGuid(), "Fixture manually recorded nearby", start, start, 0, 179.99985);
        (await api.PostAsJsonAsync("location-history/manual-visits", visit)).EnsureSuccessStatusCode();
        var nearby = new LocationSearchQuery(From: date, To: date, Near: new(0, 179.9999));
        async Task<LocationSearchPage> Search(LocationSearchQuery query)
        {
            using var response = await api.PostAsJsonAsync(search, query);
            return (await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<LocationSearchPage>())!;
        }
        var found = (await Search(nearby)).Visits;
        if (found.Count != 3 || found[0].Name != "Fixture moved inside" || found[1].Name != null ||
            found[1].Id != rows.Single(row => row.PlaceName == null).Id || found[2].Id != $"manual-{visit.Id:N}")
            throw new Exception("A map search must use exact distance across the date line, include unnamed and manual visits, and use corrected positions.");
        var wider = (await Search(nearby with { Near = new(0, 179.9999, 500) })).Visits;
        if (wider.Count != 4 || wider.All(visit => visit.Name != "Fixture outside circle") || wider.Any(visit => visit.Name == "Fixture moved outside"))
            throw new Exception("Widening the radius must find a farther visit across the date line while preserving the upper bound.");
        using (var invalid = await api.PostAsJsonAsync(search, nearby with { Near = new(91, 0) }))
            if (invalid.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Map search rejects invalid coordinates.");
        foreach (var radius in new[] { 99, 5001 })
        {
            using var invalid = await api.PostAsJsonAsync(search, nearby with { Near = new(0, 179.9999, radius) });
            if (invalid.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Map search rejects a radius outside the supported range.");
        }
        (await api.PostAsJsonAsync("routes/erase", new RoutePeriod(date, date))).EnsureSuccessStatusCode();
        if ((await Search(nearby)).Visits.Count != 0)
            throw new Exception("A map search must not rediscover erased visits.");
        Console.WriteLine("OK map search finds unnamed and manual visits, respects position corrections and erasure, and handles the date line");
    }

    static async Task CheckPlaceSearch(HttpClient api)
    {
        const string path = "location-history/search";
        var day = new DateOnly(2002, 1, 10);
        var lower = new DateTimeOffset(2002, 1, 9, 23, 0, 0, TimeSpan.Zero);
        var overnight = lower.AddMinutes(-4);
        static object Visit(DateTimeOffset start, DateTimeOffset end, string name, string? placeId = null) => new
        {
            startTime = start.ToString("O"), endTime = end.ToString("O"),
            visit = new { topCandidate = new { name, placeId, placeLocation = new { latLng = "52°, 5°" } } },
        };
        var fixtures = Enumerable.Range(1, 26).Select(index =>
        {
            var start = lower.AddMinutes(index * 3);
            return Visit(start, start.AddMinutes(2), $"Fixture %_ Court {index}");
        }).Append(Visit(overnight, lower.AddMinutes(1), "Fixture %_ Court overnight"))
          .Append(Visit(lower.AddHours(3), lower.AddHours(4), "Fixture other Court"))
          .Append(Visit(lower.AddDays(1), lower.AddDays(1).AddMinutes(2), "Fixture %_ Court next day", "fixture-court"))
          .Append(Visit(lower.AddDays(3).AddHours(12), lower.AddDays(3).AddHours(13), "Fixture Google place", "fixture-court"))
          .Append(Visit(lower.AddDays(3).AddHours(14), lower.AddDays(3).AddHours(15), "Fixture adjacent place", "fixture-other"));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { semanticSegments = fixtures });
        var preview = await Upload(api, "preview", bytes);
        await Upload(api, "import", bytes, preview.Digest);
        async Task<LocationSearchPage> Search(LocationSearchQuery query)
        {
            using var response = await api.PostAsJsonAsync(path, query);
            response.EnsureSuccessStatusCode();
            return (await response.Content.ReadFromJsonAsync<LocationSearchPage>())!;
        }

        var query = new LocationSearchQuery("%_ cOuRt", day, day);
        var first = await Search(query);
        var rest = await Search(query with { Cursor = first.NextCursor });
        if (first.Visits.Count != 25 || first.NextCursor == null || rest.Visits.Count != 2 || rest.NextCursor != null ||
            first.Visits.Concat(rest.Visits).Select(row => row.Id).Distinct().Count() != 27 ||
            rest.Visits[^1] is not { Name: "Fixture %_ Court overnight" } overnightMatch ||
            overnightMatch.Day != day || overnightMatch.StartMs != overnight.ToUnixTimeMilliseconds())
            throw new Exception("Place search must match a literal name, page without overlap and open an overnight visit within the selected range.");
        using (var mismatch = await api.PostAsJsonAsync(path, query with { Term = "other", Cursor = first.NextCursor }))
            if (mismatch.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("A place cursor cannot be reused with different filters.");
        var selected = (await api.GetFromJsonAsync<LocationTimelineDay>($"location-history/day?day=2002-01-10&visit={overnightMatch.Id}"))!;
        if (selected.Google.First().Id != overnightMatch.Id || selected.Google.First().Latitude != 52 ||
            selected.Navigation != new LocationDayNavigation(new(2002, 1, 9), new(2002, 1, 11)))
            throw new Exception("Opening a search result must prioritize its exact visit and map evidence.");
        (await api.PostAsJsonAsync("routes/erase", new RoutePeriod(day, day))).EnsureSuccessStatusCode();
        if ((await Search(query)).Visits.Count != 0)
            throw new Exception("Erased visits cannot remain discoverable by place name.");
        var retained = await Day(api, "2002-01-11");
        await NameVisit(api, retained, "Fixture retained alias", reuse: true, radiusMeters: 190);
        var named = (await Day(api, "2002-01-11")).Records.Single();
        var laterArrival = lower.AddDays(2).AddHours(1).ToUnixTimeMilliseconds();
        (await api.PostAsJsonAsync("location-history/visit-time", new VisitTimeEdit(retained.Day,
            named.Id, laterArrival, laterArrival + 60_000, named.VisitName!.Revision))).EnsureSuccessStatusCode();
        var movedDay = await Day(api, "2002-01-12");
        var movedVisit = movedDay.Records.Single();
        var pin = new VisitPositionEdit(movedDay.Day, movedVisit.Id, 51.9, 5.2, movedVisit.VisitName!.Revision);
        using (var partial = await api.PostAsJsonAsync("location-history/visit-position", pin with { Longitude = null }))
            if (partial.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("A visit correction requires both coordinates.");
        using (var invalid = await api.PostAsJsonAsync("location-history/visit-position", pin with { Latitude = 91 }))
            if (invalid.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("A corrected visit position must be within geographic bounds.");
        using (var saved = await api.PostAsJsonAsync("location-history/visit-position", pin))
            saved.EnsureSuccessStatusCode();
        using (var stale = await api.PostAsJsonAsync("location-history/visit-position", pin with { Latitude = 52.3 }))
            if (stale.StatusCode != HttpStatusCode.Conflict)
                throw new Exception("A position edit cannot overwrite a newer revision.");
        var corrected = (await Day(api, "2002-01-12")).Records.Single();
        if (corrected.Latitude != movedVisit.Latitude || corrected.Longitude != movedVisit.Longitude
            || corrected.VisitName is not { Position: { Latitude: 51.9, Longitude: 5.2 }, ArrivalMs: not null })
            throw new Exception("The corrected pin must coexist with its original position and corrected time.");
        var matches = (await Search(new("Fixture retained alias"))).Visits;
        var movedMatch = matches.Single(row => row.Day == new DateOnly(2002, 1, 12));
        if ((await Day(api, "2002-01-11")).Records.Count != 0 ||
            (await Day(api, "2002-01-12")).Records.Single().StartMs != named.StartMs ||
            movedMatch.Day != new DateOnly(2002, 1, 12) || movedMatch.StartMs != laterArrival)
            throw new Exception("An imported visit moves on the calendar and in search while retaining its source times.");
        var afterErasure = (await api.GetFromJsonAsync<LocationTimelineDay>("location-history/day?day=2002-01-09"))!;
        if (afterErasure.Navigation?.Next != new DateOnly(2002, 1, 12))
            throw new Exception("Location day navigation must skip the erased date and use the new date of a corrected Google visit.");
        if (matches.Count != 2 || matches[0].Day != new DateOnly(2002, 1, 13))
            throw new Exception("Place search finds later visits to the same explicit Google place.");
        await CheckRepeatedGoogleVisit(api, "Fixture retained alias");
        await CheckMonth(api);
        Console.WriteLine("OK private place search matches literal names, pages by visit and opens a calendar day across midnight");
    }

    static async Task CheckSavedPlaces(HttpClient api)
    {
        const string searchPath = "location-history/search";
        var anchorDay = new DateOnly(2011, 2, 15);
        var pastDay = anchorDay.AddDays(-1);
        var from = new DateTimeOffset(2011, 2, 14, 8, 0, 0, TimeSpan.Zero);
        object Visit(DateTimeOffset start, string name, string? placeId, string? point = null) => new
        {
            startTime = start.ToString("O"), endTime = start.AddMinutes(2).ToString("O"),
            visit = new { topCandidate = new { name, placeId, placeLocation = new { latLng = point } } },
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { semanticSegments = Enumerable.Range(0, 27)
            .Select(i => Visit(from.AddMinutes(i * 5), "Earlier saved place visit", "fixture-saved-place"))
            .Append(Visit(from.AddHours(4), "Nearby place with another identity", "fixture-neighbor", "50°, 4°"))
            .Append(Visit(from.AddHours(5), "Nearby visit without identity", null, "50.0004°, 4°"))
            .Append(Visit(from.AddHours(6), "Earlier visit without a pin", "fixture-id-only"))
            .Append(Visit(from.AddHours(7), "Farther visit without identity", null, "50.002°, 4°"))
            .Append(Visit(from.AddDays(1), "Saved place anchor", "fixture-saved-place", "50°, 4°"))
            .Append(Visit(from.AddDays(1).AddHours(1), "Saved place without a pin", "fixture-id-only")) });
        await Upload(api, "import", bytes, (await Upload(api, "preview", bytes)).Digest);
        var anchors = (await Day(api, "2011-02-15")).Records;
        foreach (var row in anchors)
        {
            using var named = await api.PostAsJsonAsync("location-history/visit-name", new VisitNameEdit(anchorDay, row.Id,
                row.PlaceName, null, ReuseName: true));
            named.EnsureSuccessStatusCode();
        }
        async Task<LocationPlaceDirectoryReport> Places() =>
            (await api.GetFromJsonAsync<LocationPlaceDirectoryReport>("location-history/places"))!;
        async Task<LocationSearchPage> Search(LocationSearchQuery query)
        {
            using var response = await api.PostAsJsonAsync(searchPath, query);
            return (await response.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<LocationSearchPage>())!;
        }
        var directory = await Places();
        var place = directory.Places.Single(item => item.Name == "Saved place anchor");
        var unpinned = directory.Places.Single(item => item.Name == "Saved place without a pin");
        if (place.Day != anchorDay || anchors.Single(row => row.Id == place.VisitId).PlaceId != "fixture-saved-place")
            throw new Exception("A saved place must open the date and ID of its original visit.");
        var query = new LocationSearchQuery(From: pastDay, To: pastDay, IncludePhoneNames: true, SavedPlace: place.Id);
        var first = await Search(query);
        var second = await Search(query with { Cursor = first.NextCursor });
        var matches = first.Visits.Concat(second.Visits).ToArray();
        if (first.NextCursor == null || second.NextCursor != null || matches.Length != 28 || matches.Select(row => row.Id).Distinct().Count() != 28
            || matches.Count(row => row.Name == "Earlier saved place visit") != 27 || matches[0].Name != "Nearby visit without identity")
            throw new Exception("Saved place search must find earlier matching IDs, include nearby unidentified visits and skip other known places.");
        using (var wrongCursor = await api.PostAsJsonAsync(searchPath, query with { SavedPlace = unpinned.Id, Cursor = first.NextCursor }))
            if (wrongCursor.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("A saved place cursor must be bound to the selected place.");
        var idOnly = await Search(query with { SavedPlace = unpinned.Id });
        if (idOnly.Visits.Single().Name != "Earlier visit without a pin")
            throw new Exception("A Google place can be searched without a geographic position.");
        if (place.RadiusMeters != 100 || unpinned.RadiusMeters != null)
            throw new Exception("Existing map pins use a default radius, and identity-only places have no geographic boundary.");
        var source = (await Day(api, "2011-02-15")).Records.Single(row => row.Id == place.VisitId);
        var edit = new VisitNameEdit(anchorDay, source.Id, place.Name, source.VisitName!.Revision, true, 250);
        foreach (var invalid in new[] { edit with { RadiusMeters = 24 }, edit with { RadiusMeters = 5001 },
            edit with { ReuseName = false } })
            if ((await api.PostAsJsonAsync("location-history/visit-name", invalid)).StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("A radius requires a reusable rule and a value within the supported range.");
        using (var saved = await api.PostAsJsonAsync("location-history/visit-name", edit))
            if ((await saved.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<VisitName>()) is not { RadiusMeters: 250 })
                throw new Exception("Radius edits return the persisted value.");
        using (var stale = await api.PostAsJsonAsync("location-history/visit-name", edit))
            if (stale.StatusCode != HttpStatusCode.Conflict)
                throw new Exception("A stale revision cannot overwrite a saved place radius.");
        using (var staleCursor = await api.PostAsJsonAsync(searchPath, query with { Cursor = first.NextCursor }))
            if (staleCursor.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("A saved place cursor must be bound to the selected radius.");
        var expanded = await Search(query);
        if (expanded.Visits[0].Name != "Farther visit without identity" ||
            (await Places()).Places.Single(item => item.Id == place.Id).RadiusMeters != 250)
            throw new Exception("The saved place directory and search must use the changed radius.");
        (await api.PostAsJsonAsync("routes/erase", new RoutePeriod(anchorDay, anchorDay))).EnsureSuccessStatusCode();
        if ((await Places()).Places.Any(item => item.Id == place.Id || item.Id == unpinned.Id) || (await Search(query)).Visits.Count != 0)
            throw new Exception("Erasing the source visit must also revoke its saved place reference.");
        Console.WriteLine("OK private saved places open their source visit and find earlier returns by identity or nearby coordinates");
    }

    static async Task SeedTakeout(HttpClient api)
    {
        const string zip = "application/zip";
        var file = Archive(
            ("Takeout/Location History (Timeline)/Records.json", Locations),
            ("Takeout/Location History (Timeline)/Semantic Location History/2017/2017_JANUARY.json", Semantic),
            ("Takeout/Chrome/Records.json", Locations.Replace("522000001", "899000001")));
        var preview = await Upload(api, "preview", file, mediaType: zip);
        if (preview is not { Visits: 1, Trips: 1, Positions: 2, PathPoints: 1, RouteGeometries: 1, IgnoredFiles: 1, Importable: 5 }
            || !preview.Formats.SequenceEqual(new[] { "takeout-records", "takeout-semantic" }))
            throw new Exception("A Takeout ZIP preview must recognise both location formats and skip unrelated products.");
        var broken = Archive(("Records.json", Locations), ("2017_JANUARY.json", Semantic[..^7]));
        using (var failed = await Send(api, "import", broken, Convert.ToHexString(SHA256.HashData(broken)), zip))
            if (failed.StatusCode != HttpStatusCode.BadRequest || (await Day(api, TakeoutDay)).Records.Count != 0)
                throw new Exception("A malformed recognized Takeout member must roll back the entire archive.");
        await Upload(api, "import", file, preview.Digest, zip);
        await CheckTakeoutDay(api);
        var timeline = (await api.GetFromJsonAsync<LocationTimelineDay>("location-history/day?day=" + TakeoutDay))!;
        if (timeline.Google.Count != 5 || !timeline.Google.Any(r => r.RouteEvidence?.Waypoints.Count == 2))
            throw new Exception("The combined day must preserve the evidence necessary to draw a map.");
        var trip = timeline.Google.Single(row => row.Kind == "trip");
        (await api.PostAsJsonAsync("location-history/trip-mode", new TripModeEdit(timeline.Day, trip.Id, "IN_TRAIN", null)))
            .EnsureSuccessStatusCode();

        var records = Encoding.UTF8.GetBytes(Locations);
        var seen = await Upload(api, "preview", records);
        if (seen is not { Duplicates: 2, Importable: 0 })
            throw new Exception("The same records restored from standalone JSON must match records from a ZIP.");

        var extra = Encoding.UTF8.GetBytes(Semantic.Replace(TakeoutDay, TakeoutErasedDay));
        var next = await Upload(api, "preview", extra);
        await Upload(api, "import", extra, next.Digest);
        Console.WriteLine("OK Google Takeout ZIP and JSON preserve visits, both timestamp formats and separate untimed route geometry");
    }

    static async Task CheckTakeoutDay(HttpClient api)
    {
        var day = await Day(api, TakeoutDay);
        var trip = day.Records.Single(r => r.Kind == "trip");
        if (day.Records.Count != 5 || trip.RouteEvidence is not { Source: "INFERRED", Waypoints.Count: 2 }
            || !trip.RouteEvidence.Waypoints[0].GapBefore || trip.RouteEvidence.Waypoints[1].GapBefore
            || trip is not { Probability: 0.75, Category: "IN_BUS" }
            || !day.Records.Any(r => r is { PlaceName: "Fixture library", StartMs: 1484989200000, Probability: 0.8 })
            || !day.Records.Any(r => r is { Kind: "position", StartMs: 1484989143000, AltitudeMeters: -7, AccuracyMeters: 13 })
            || day.Records.Count(r => r.Kind == "path") != 1)
            throw new Exception("Takeout coordinates, route geometry and time evidence must survive together without invented timestamps.");
    }

    internal static async Task Erase(HttpClient api)
    {
        var selection = (await Day(api, SelectiveDay)).Records;
        var visit = selection.Single(row => row.PlaceName == "Fixture single erasure");
        var trip = selection.Single(row => row.Kind == "trip");
        var path = ImportPath + "records/";
        if (await DeleteRecord(api, path + visit.Id, null) != (HttpStatusCode)428 ||
            await DeleteRecord(api, path + trip.Id, trip.Id) != HttpStatusCode.PreconditionFailed ||
            await DeleteRecord(api, path + selection.Single(row => row.Kind == "path").Id,
                selection.Single(row => row.Kind == "path").Id) != HttpStatusCode.NotFound ||
            await DeleteRecord(api, path + visit.Id, visit.Id) != HttpStatusCode.NoContent ||
            await DeleteRecord(api, path + visit.Id, visit.Id) != HttpStatusCode.NoContent ||
            await DeleteRecord(api, path + trip.Id, trip.TripMode!.Revision.ToString()) != HttpStatusCode.NoContent)
            throw new Exception("Individual erasure requires the current revision, is retry-safe and accepts only visits and trips.");
        await CheckSelectiveErasure(api);

        var day = DateOnly.ParseExact(ErasedDay, "yyyy-MM-dd");
        (await api.PostAsJsonAsync("routes/erase", new RoutePeriod(day, day))).EnsureSuccessStatusCode();
        using var content = new StringContent(Sample, Encoding.UTF8);
        content.Headers.ContentType = new("application/json");
        using var response = await api.PostAsync(ImportPath + "preview", content);
        response.EnsureSuccessStatusCode();
        var inventory = await response.Content.ReadFromJsonAsync<GoogleTimelineInventory>();
        if (inventory is not { Excluded: 6, Importable: 0 } || (await Day(api, ErasedDay)).Records.Count != 0)
            throw new Exception("Erasing a location day removes Google records and prevents their import again.");
        var takeoutDay = DateOnly.ParseExact(TakeoutErasedDay, "yyyy-MM-dd");
        (await api.PostAsJsonAsync("routes/erase", new RoutePeriod(takeoutDay, takeoutDay))).EnsureSuccessStatusCode();
        if ((await Day(api, TakeoutErasedDay)).Records.Count != 0)
            throw new Exception("A Takeout route's untimed geometry must share its trip's erasure.");
    }

    internal static async Task VerifyRestored(HttpClient api)
    {
        await CheckSelectiveErasure(api);
        if ((await Day(api, ErasedDay)).Records.Count != 0 || (await Day(api, RetainedDay)).Records.Count != 1
            || (await Day(api, TakeoutErasedDay)).Records.Count != 0)
            throw new Exception("Portable restore must keep Google history while applying newer location erasures.");
        await CheckTakeoutDay(api);
        Console.WriteLine("OK portable archive restores retained Google locations and honors newer location erasure");
        var restoredMode = (await Day(api, TakeoutDay)).Records.Single(row => row.Kind == "trip");
        if (restoredMode.TripMode?.Mode != "IN_TRAIN" || restoredMode.Category != "IN_BUS")
            throw new Exception("Portable restore retains a manually corrected mode beside its source classification.");
        var restoredNames = await Day(api, "2002-01-12");
        if (restoredNames.Records.Single().VisitName is not
            { Name: "Fixture retained alias", ArrivalMs: not null, Position: { Latitude: 51.9, Longitude: 5.2 },
                ReuseName: true, RadiusMeters: 190 } alias)
            throw new Exception("Portable restore must retain the visit's own name, position and corrected times.");
        await CheckRepeatedGoogleVisit(api, "Fixture retained alias");
        await CheckMonth(api);
        var restoredVisitId = restoredNames.Records.Single().Id;
        using var resetTime = await api.PostAsJsonAsync("location-history/visit-time", new VisitTimeEdit(restoredNames.Day,
            restoredVisitId, null, null, alias.Revision));
        resetTime.EnsureSuccessStatusCode();
        var reset = (await resetTime.Content.ReadFromJsonAsync<VisitName>())!;
        if (reset.Name != alias.Name || reset.Position != alias.Position || !reset.ReuseName || (await Day(api, "2002-01-12")).Records.Count != 0)
            throw new Exception("Resetting corrected times moves the visit back while retaining its custom name and position.");
        using var resetPosition = await api.PostAsJsonAsync("location-history/visit-position",
            new VisitPositionEdit(new(2002, 1, 11), restoredVisitId, null, null, reset.Revision));
        resetPosition.EnsureSuccessStatusCode();
        var originalPosition = (await resetPosition.Content.ReadFromJsonAsync<VisitName>())!;
        if (originalPosition.Position != null || originalPosition.Name != alias.Name || !originalPosition.ReuseName)
            throw new Exception("Restoring a visit's position preserves its name.");
        (await api.PostAsJsonAsync("location-history/visit-name", new VisitNameEdit(new(2002, 1, 11),
            restoredVisitId, null, originalPosition.Revision))).EnsureSuccessStatusCode();
        await CheckRepeatedGoogleVisit(api, null);
        if ((await Day(api, "2002-01-11")).Records.Single().PlaceName != "Fixture %_ Court next day")
            throw new Exception("Resetting a name must recover the imported source name without modifying it.");
        using var search = await api.PostAsJsonAsync("location-history/search", new LocationSearchQuery("Fixture private erased visit"));
        search.EnsureSuccessStatusCode();
        if ((await search.Content.ReadFromJsonAsync<LocationSearchPage>())!.Visits.Count != 0)
            throw new Exception("A restored archive must not expose a custom name from an erased day.");
        var phone = (await api.GetFromJsonAsync<LocationTimelineDay>("location-history/day?day=2026-04-04"))!;
        if (!phone.PhoneActivity.Any(row => row.Kind == "stop" && row.VisitName?.Name == "Fixture retained phone name"))
            throw new Exception("Portable restore must retain a phone stop name with its original observation.");
    }

    static async Task CheckSelectiveErasure(HttpClient api)
    {
        var replay = Encoding.UTF8.GetBytes(SelectiveEraseFixture);
        var preview = await Upload(api, "preview", replay);
        var applied = await Upload(api, "import", replay, preview.Digest);
        using var sample = JsonDocument.Parse(replay);
        var testVariants = sample.RootElement.GetProperty("semanticSegments");
        var variant = testVariants[2].GetRawText().Replace("IN_BUS", "IN_CAR");
        var fresh = await Upload(api, "preview", Encoding.UTF8.GetBytes($$"""
            {"semanticSegments":[{{testVariants[2]}},{{variant}}]}
            """));
        var retained = (await Day(api, SelectiveDay)).Records;
        if (preview is not { Excluded: 2, Duplicates: 2, Importable: 0 } || applied.Importable != 0 ||
            fresh is not { Excluded: 1, Conflicts: 0, Importable: 1 } ||
            !retained.Any(row => row.PlaceName == "Fixture preserved variant") ||
            retained.Count != 2 || retained.All(row => row.Kind != "path"))
            throw new Exception("Reimport and restore must retain neighbors, keep erased records out and never compare against an erased counterpart.");
    }

    static async Task<HttpStatusCode> DeleteRecord(HttpClient api, string path, string? revision)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, path);
        if (revision != null) request.Headers.IfMatch.ParseAdd($"\"{revision}\"");
        using var response = await api.SendAsync(request);
        return response.StatusCode;
    }

    static async Task CheckRepeatedGoogleVisit(HttpClient api, string? expected)
    {
        var day = (await api.GetFromJsonAsync<LocationTimelineDay>("location-history/day?day=2002-01-13"))!;
        if (day.Google.Single(row => row.PlaceId == "fixture-court") is not { PlaceName: "Fixture Google place" } visit
            || visit.ReusedName != expected || day.Google.Single(row => row.PlaceId == "fixture-other").ReusedName != null)
            throw new Exception("Google place identity must preserve the source name and exclude a neighboring place at the same coordinates.");
    }

    static async Task CheckMonth(HttpClient api)
    {
        using (var invalid = await api.GetAsync("location-history/month?month=2002-01-02"))
            if (invalid.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("Month discovery requires the first day of a month.");
        var month = (await api.GetFromJsonAsync<LocationCalendarMonth>("location-history/month?month=2002-01-01"))!;
        if (month.Month != new DateOnly(2002, 1, 1) || month.Days.Count != 31 ||
            month.Days[9] is not { Day: 10, Google: false, Phone: false, Erased: true } ||
            month.Days[10].Google || !month.Days[11].Google || !month.Days[12].Google)
            throw new Exception("The calendar shows corrected Google visit dates and month boundaries without exposing erased records.");
    }

    static async Task NameVisit(HttpClient api, GoogleTimelineDay day, string name, bool? reuse = null, int? radiusMeters = null)
    {
        var visit = day.Records.Single(row => row.Kind == "visit");
        (await api.PostAsJsonAsync("location-history/visit-name", new VisitNameEdit(day.Day, visit.Id, name, null, reuse, radiusMeters)))
            .EnsureSuccessStatusCode();
    }

    static byte[] Archive(params (string Path, string Content)[] files)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (path, content) in files)
            {
                using var entry = new StreamWriter(zip.CreateEntry(path).Open());
                entry.Write(content);
            }
        return buffer.ToArray();
    }

    internal static async Task<GoogleTimelineInventory> Upload(HttpClient api, string operation, byte[] bytes,
        string? digest = null, string mediaType = "application/json")
    {
        using var response = await Send(api, operation, bytes, digest, mediaType);
        if (!response.IsSuccessStatusCode)
            throw new Exception($"Timeline {operation} failed: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<GoogleTimelineInventory>())!;
    }

    static async Task<HttpResponseMessage> Send(HttpClient api, string operation, byte[] bytes,
        string? digest = null, string mediaType = "application/json")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ImportPath + operation) { Content = new ByteArrayContent(bytes) };
        request.Content.Headers.ContentType = new(mediaType);
        if (digest != null) request.Headers.IfMatch.ParseAdd($"\"{digest}\"");
        return await api.SendAsync(request);
    }

    static async Task<GoogleTimelineDay> Day(HttpClient api, string day) =>
        (await api.GetFromJsonAsync<GoogleTimelineDay>(ImportPath + "day?day=" + day))!;
}
