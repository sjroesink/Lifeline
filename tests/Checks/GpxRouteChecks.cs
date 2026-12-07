using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Life;

static class GpxRouteChecks
{
    internal static async Task Run(HttpClient owner, HttpClient phone, Guid deviceId,
        Func<RouteBatch, Task<JsonElement>> send, string installationKey)
    {
        const string day = "2004-10-31";
        const string fixture = """
            <gpx xmlns="http://www.topografix.com/GPX/1/1" version="1.1" creator="Fixture">
              <wpt lat="20" lon="5"><time>2004-10-31T01:00:00Z</time></wpt>
              <trk><trkseg>
                <trkpt lat="51.5" lon="4.20001"><time>2004-10-31T02:08:00+02:00</time></trkpt>
                <trkpt lat="51.5" lon="4.20002"><time>2004-10-31T02:08:00+01:00</time></trkpt>
                <trkpt lat="51.5" lon="4.20002"><time>2004-10-31T01:08:00Z</time></trkpt>
                <trkpt lat="51.5" lon="4.20003"><time>2004-10-31T01:15:00Z</time></trkpt>
                <trkpt lat="51.5" lon="4.20004"><time>2004-10-31T01:20:00</time></trkpt>
                <trkpt lat="51.5" lon="4.20005"><time>2004-10-31T02:00:00Z</time></trkpt>
                <trkpt lat="51.5" lon="4.20006"><time>2004-10-31T02:10:00Z</time></trkpt>
              </trkseg><trkseg>
                <trkpt lat="51.6" lon="4.3"><time>2004-11-01T00:03:00+01:00</time></trkpt>
              </trkseg><trkseg>
                <trkpt lat="51.7" lon="4.4"><time>2004-11-02T10:00:00+01:00</time></trkpt>
              </trkseg></trk>
            </gpx>
            """;
        var knownAt = DateTimeOffset.Parse("2004-10-31T02:00:00Z").ToUnixTimeMilliseconds();
        var known = new RouteSample(Guid.NewGuid(), Guid.NewGuid(), knownAt, knownAt, 180_000_000_000,
            51.5, 4.20005, 5, "fixture", true, "MOVING", 30, true, "Europe/Amsterdam", false);
        await send(new RouteBatch(Guid.NewGuid(), installationKey, [known]));

        static async Task<HttpResponseMessage> File(HttpClient client, string path, string xml, string? digest = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "routes/gpx/" + path)
            { Content = new StringContent(xml, Encoding.UTF8, "application/gpx+xml") };
            if (digest != null) request.Headers.TryAddWithoutValidation("If-Match", $"\"{digest}\"");
            return await client.SendAsync(request);
        }
        async Task<GpxRouteInventory> Post(string path, string xml, string? digest = null)
        {
            using var reply = await File(owner, path, xml, digest);
            if (!reply.IsSuccessStatusCode) throw new Exception($"The GPX {path} request returned {(int)reply.StatusCode}.");
            if (reply.Headers.CacheControl?.NoStore != true) throw new Exception("GPX inventory must remain private.");
            return (await reply.Content.ReadFromJsonAsync<GpxRouteInventory>())!;
        }
        using var denied = await File(phone, "preview", fixture);
        using var missingReview = await File(owner, "import", fixture);
        using var malformed = await File(owner, "preview", fixture[..^6]);
        if (denied.StatusCode != HttpStatusCode.Unauthorized || missingReview.StatusCode != HttpStatusCode.BadRequest
            || malformed.StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("GPX import must reject unauthorised, unreviewed and incomplete documents.");
        var preview = await Post("preview", fixture);
        if (preview is not { Points: 8, Skipped: 1, Tracks: 1, Importable: 6, Duplicates: 2, Excluded: 0, Imported: 0 }
            || preview.From != new DateOnly(2004, 10, 31) || preview.To != new DateOnly(2004, 11, 2))
            throw new Exception("GPX preview must report coverage, malformed track points and existing exact matches.");
        var locationDay = "location-history/day?day=" + day;
        if ((await owner.GetFromJsonAsync<LocationTimelineDay>(locationDay))!.Phone.Count != 1)
            throw new Exception("GPX preview must leave the timeline untouched.");
        using var replaced = await File(owner, "import", fixture.Replace("Fixture", "Replacement"), preview.Digest);
        if (replaced.StatusCode != HttpStatusCode.PreconditionFailed)
            throw new Exception("GPX confirmation must match the exact previewed bytes.");

        var erased = new DateOnly(2004, 11, 1);
        (await owner.PostAsJsonAsync("routes/erase", new RoutePeriod(erased, erased))).EnsureSuccessStatusCode();
        var imported = await Task.WhenAll(Post("import", fixture, preview.Digest), Post("import", fixture, preview.Digest));
        if (imported.Sum(result => result.Imported) != 5 || imported.Any(result => result.Excluded != 1)
            || imported.Single(result => result.Imported > 0).FirstImportedDay != preview.From)
            throw new Exception("Concurrent GPX confirmation must honor exclusions created since preview and store each point once.");
        var report = (await owner.GetFromJsonAsync<LocationTimelineDay>(locationDay))!;
        var points = report.Phone.Where(point => point.ImportedGpx).ToArray();
        if (points.Length != 4 || !points.Select(point => point.GapBefore).SequenceEqual([true, false, true, true])
            || points[1].ObservedAt - points[0].ObservedAt != 3_600_000 || points.Any(point => point.AccuracyMeters != null)
            || report.PhoneActivity.Any())
            throw new Exception("GPX must retain distinct repeated-hour fixes and logical breaks with no inferred device observations.");
        var permission = $"mobile-devices/{deviceId}/location-history";
        (await owner.PutAsJsonAsync(permission, new LocationHistoryAccess(true))).EnsureSuccessStatusCode();
        var native = (await phone.GetFromJsonAsync<LocationTimelineDay>("/api/mobile/v1/" + locationDay))!;
        if (!native.Phone.SequenceEqual(report.Phone)) throw new Exception("Android must receive the same GPX provenance and positions.");
        const string periodPath = "/api/mobile/v1/location-history/export-period";
        const string period = periodPath + "?from=" + day + "&to=2004-11-02";
        using var rejectedRange = await phone.GetAsync(periodPath + "?from=2004-10-01&to=2004-11-02");
        using var rejectedOrder = await phone.GetAsync(periodPath + "?from=2004-11-02&to=" + day);
        if (rejectedRange.StatusCode != HttpStatusCode.BadRequest || rejectedOrder.StatusCode != HttpStatusCode.BadRequest)
            throw new Exception("Mobile location export must validate the requested date range.");
        using var nativePeriod = await phone.GetAsync(period);
        nativePeriod.EnsureSuccessStatusCode();
        if (nativePeriod.Content.Headers.ContentType?.MediaType != "application/x-ndjson" ||
            nativePeriod.Headers.CacheControl?.NoStore != true)
            throw new Exception("Mobile location export must be private and use newline-delimited day reports.");
        var days = (await nativePeriod.Content.ReadAsStringAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        if (days.Length != 4 || days[3] != """{"complete":true}""" ||
            JsonSerializer.Deserialize<LocationTimelineDay>(days[0], json) is not { } first ||
            first.Day != DateOnly.Parse(day) || first.Zone != native.Zone || !first.Phone.SequenceEqual(native.Phone) ||
            JsonSerializer.Deserialize<LocationTimelineDay>(days[1], json) is not { } middle ||
            middle.Day != erased || middle.Phone.Count != 0 ||
            JsonSerializer.Deserialize<LocationTimelineDay>(days[2], json) is not { } last ||
            last.Day != new DateOnly(2004, 11, 2) || last.Phone.Count(point => point.ImportedGpx) != 1)
            throw new Exception("Mobile location export must return ordered calendar days and preserve GPX provenance and erasure.");
        (await owner.PutAsJsonAsync(permission, new LocationHistoryAccess(false))).EnsureSuccessStatusCode();
        using var deniedPeriod = await phone.GetAsync(period);
        using var unpaired = await owner.GetAsync(period);
        if (deniedPeriod.StatusCode != HttpStatusCode.Forbidden || unpaired.StatusCode != HttpStatusCode.Unauthorized ||
            (await deniedPeriod.Content.ReadAsStringAsync()).Length != 0)
            throw new Exception("Mobile location export must require a paired phone with the current location history permission.");

        var version10 = fixture.Replace("GPX/1/1", "GPX/1/0").Replace("version=\"1.1\"", "version=\"1.0\"");
        if (await Post("preview", version10) is not { Importable: 0, Duplicates: 7, Excluded: 1 })
            throw new Exception("GPX 1.0 and 1.1 must match the same retained observations.");
        var exported = await owner.GetStringAsync("routes/gpx?from=" + day + "&to=2004-11-02");
        var gpx = XDocument.Parse(exported);
        XNamespace ns = "http://www.topografix.com/GPX/1/1";
        if (gpx.Descendants(ns + "trkpt").Count() != 6 || gpx.Descendants(ns + "trkseg").Count() != 5
            || await Post("preview", exported) is not { Duplicates: 6, Importable: 0 })
            throw new Exception("GPX export and reimport must preserve retained observations and segment boundaries.");
        Console.WriteLine("OK private GPX preview, exact confirmation, repeated clock times, erasure, deduplication and shared timeline");
    }
}
