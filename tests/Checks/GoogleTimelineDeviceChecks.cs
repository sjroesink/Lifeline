using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Life;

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

    internal static async Task Seed(HttpClient api)
    {
        var archive = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(Sample.Replace(
            "\"visit\":{", "\"ignored\":\"" + new string('x', 70_000) + "\",\"visit\":{"))).ToArray();
        var preview = await Upload("preview", archive);
        if (preview is not { Visits: 1, Trips: 1, PathPoints: 3, Positions: 1, Skipped: 3, Importable: 6 }
            || preview.From != new DateOnly(2024, 10, 27) || (await Day(api, ErasedDay)).Records.Count != 0)
            throw new Exception("A Google preview must parse a streamed export and leave the timeline untouched.");

        var modified = archive.Concat(" "u8.ToArray()).ToArray();
        using (var mismatch = await Send("import", modified, preview.Digest))
            if (mismatch.StatusCode != HttpStatusCode.PreconditionFailed)
                throw new Exception("Only the exact bytes previewed can be imported.");
        using (var truncated = await Send("preview", archive[..^7]))
            if (truncated.StatusCode != HttpStatusCode.BadRequest)
                throw new Exception("A truncated Google export must fail rather than accept its partial contents.");
        if ((await Day(api, ErasedDay)).Records.Count != 0)
            throw new Exception("A failed Google import must leave the timeline untouched.");

        var imports = await Task.WhenAll(Upload("import", archive, preview.Digest), Upload("import", archive, preview.Digest));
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
        var keepPreview = await Upload("preview", retained);
        await Upload("import", retained, keepPreview.Digest);
        Console.WriteLine("OK Google Android import streams bytes, previews without writes, rejects incomplete input and deduplicates concurrent confirmation");

        async Task<GoogleTimelineInventory> Upload(string operation, byte[] bytes, string? digest = null)
        {
            using var response = await Send(operation, bytes, digest);
            if (!response.IsSuccessStatusCode)
                throw new Exception($"Timeline {operation} failed: {await response.Content.ReadAsStringAsync()}");
            return (await response.Content.ReadFromJsonAsync<GoogleTimelineInventory>())!;
        }

        async Task<HttpResponseMessage> Send(string operation, byte[] bytes, string? digest = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, ImportPath + operation)
            {
                Content = new ByteArrayContent(bytes)
            };
            request.Content.Headers.ContentType = new("application/json");
            if (digest != null) request.Headers.IfMatch.ParseAdd($"\"{digest}\"");
            return await api.SendAsync(request);
        }
    }

    internal static async Task Erase(HttpClient api)
    {
        var day = DateOnly.ParseExact(ErasedDay, "yyyy-MM-dd");
        (await api.PostAsJsonAsync("routes/erase", new RoutePeriod(day, day))).EnsureSuccessStatusCode();
        using var content = new StringContent(Sample, Encoding.UTF8);
        content.Headers.ContentType = new("application/json");
        using var response = await api.PostAsync(ImportPath + "preview", content);
        response.EnsureSuccessStatusCode();
        var inventory = await response.Content.ReadFromJsonAsync<GoogleTimelineInventory>();
        if (inventory is not { Excluded: 6, Importable: 0 } || (await Day(api, ErasedDay)).Records.Count != 0)
            throw new Exception("Erasing a location day removes Google records and prevents their import again.");
    }

    internal static async Task VerifyRestored(HttpClient api)
    {
        if ((await Day(api, ErasedDay)).Records.Count != 0 || (await Day(api, RetainedDay)).Records.Count != 1)
            throw new Exception("Portable restore must keep Google history while applying newer location erasures.");
        Console.WriteLine("OK portable archive restores retained Google locations and honors newer location erasure");
    }

    static async Task<GoogleTimelineDay> Day(HttpClient api, string day) =>
        (await api.GetFromJsonAsync<GoogleTimelineDay>(ImportPath + "day?day=" + day))!;
}
