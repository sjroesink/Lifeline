using System.Data;
using Npgsql;

namespace Life;

internal sealed record VisitMapEntry(string Id, DateOnly Day, long StartMs, long? EndMs, string? Name, string Source);
internal sealed record VisitMapPin(string Id, double Latitude, double Longitude, IReadOnlyList<VisitMapEntry> Visits);
internal sealed record VisitMapReport(DateOnly From, DateOnly To, string Zone, bool LocalBasemap, int DaysWithData,
    int ErasedDays, bool Truncated, IReadOnlyList<VisitMapPin> Pins, IReadOnlyList<VisitMapEntry> Unmapped);

internal static class LocationVisitMap
{
    const string Path = "/location-history/visit-map";
    const int MaximumDays = 31;
    const int MaximumVisits = 360;
    const int CaptionLength = 180;
    sealed record Visit(VisitMapEntry Entry, ActivityCoordinate? Position, string? Companion = null);

    internal static void Map(RouteGroupBuilder owner) =>
        owner.MapGet(Path, Owner).Produces<VisitMapReport>().Produces(400);

    internal static void MapMobile(RouteGroupBuilder phone) =>
        phone.MapGet(Path, Mobile).ExcludeFromDescription();

    static Task<IResult> Owner(DateOnly from, DateOnly to, TimeZoneInfo zone, IConfiguration cfg, NpgsqlDataSource db, CancellationToken ct) =>
        Read(from, to, null, zone, LocationTimeline.HasLocalBasemap(cfg), db, ct);

    static Task<IResult> Mobile(DateOnly from, DateOnly to, HttpContext phone, TimeZoneInfo zone, NpgsqlDataSource db, CancellationToken ct) =>
        Read(from, to, phone, zone, false, db, ct);

    static async Task<IResult> Read(DateOnly from, DateOnly to, HttpContext? phone, TimeZoneInfo zone, bool localBasemap,
        NpgsqlDataSource db, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        if (phone != null)
        {
            var grant = await MobileDevices.Access(phone, connection, tx);
            if (grant == null) return Results.Unauthorized();
            if (!grant.LocationHistoryAccess) return Results.StatusCode(403);
        }
        if (to.DayNumber - from.DayNumber is < 0 or >= MaximumDays)
            throw new ArgumentException("Choose a period of up to 31 calendar days.");
        var (periodStart, periodEnd) = RouteTracks.Bounds(from, to, zone);
        var dates = Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).Select(offset => to.AddDays(-offset)).ToArray();
        var bounds = dates.Select(day => RouteTracks.Bounds(day, day, zone)).ToArray();
        var coverage = await LocationCalendar.ReadWindows(bounds, connection, tx, ct);
        var places = await LocationPlaceNames.Read(periodEnd, connection, tx, ct);
        var truncated = places.Count > LocationPlaceNames.MaximumPlaces;
        if (truncated) places = [];

        var visits = new List<Visit>(MaximumVisits);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < dates.Length; index++)
        {
            var presence = coverage[index];
            if (!presence.Google && !presence.Phone && !presence.Manual) continue;
            if (visits.Count >= MaximumVisits) { truncated = true; break; }

            var day = dates[index];
            var (start, end) = bounds[index];
            var google = presence.Google
                ? await GoogleTimelineImport.ReadDay(day, zone, start, end, connection, tx, ct, kind: "visit", newestLimit: MaximumVisits)
                : new GoogleTimelineDay(day, zone.Id, [], false);
            var (stops, phoneTruncated) = presence.Phone
                ? await LocationTimeline.ReadPhoneStopEvidence(day, zone, places, connection, tx, ct) : ([], false);
            var (manual, manualTruncated) = presence.Manual
                ? await ManualLocationVisits.ReadDay(start, end, null, connection, tx, ct, newestLimit: MaximumVisits) : ([], false);
            truncated |= google.Truncated || phoneTruncated || manualTruncated;

            var ordered = Visits(day, google.Records, stops, manual, places)
                .Where(visit => visit.Entry.StartMs >= start || start == periodStart)
                .OrderByDescending(visit => visit.Entry.StartMs).ThenBy(visit => visit.Entry.Id, StringComparer.Ordinal);
            foreach (var visit in ordered)
            {
                var previous = !seen.Add(visit.Entry.Id);
                if (visit.Companion != null) previous |= !seen.Add(visit.Companion);
                if (previous) continue;
                if (visits.Count == MaximumVisits) { truncated = true; break; }
                visits.Add(visit);
            }
        }
        await tx.CommitAsync(ct);

        var pins = visits.Where(visit => visit.Position != null)
            .GroupBy(visit => visit.Position!)
            .Select((pin, index) => new VisitMapPin($"pin-{index}", pin.Key.Latitude, pin.Key.Longitude,
                pin.Select(visit => visit.Entry).ToArray())).ToArray();
        return Results.Ok(new VisitMapReport(from, to, zone.Id, localBasemap,
            coverage.Count(day => day.Google || day.Phone || day.Manual), coverage.Count(day => day.Erased),
            truncated, pins, visits.Where(visit => visit.Position == null).Select(visit => visit.Entry).ToArray()));
    }

    static IEnumerable<Visit> Visits(DateOnly day, IReadOnlyList<GoogleTimelineRecord> google,
        IReadOnlyList<LocationActivityInterval> stops, IReadOnlyList<ManualLocationVisit> manual, IReadOnlyList<ReusablePlaceName> places)
    {
        var pairs = LocationVisitMatch.Find(google, stops).ToDictionary(pair => pair.GoogleVisitId, pair => pair.PhoneStopId);
        var phone = stops.Where(stop => stop.Kind == "stop").ToDictionary(stop => stop.Id);
        foreach (var row in google)
        {
            phone.Remove(pairs.GetValueOrDefault(row.Id) ?? "", out var paired);
            if (paired != null && paired.VisitName?.HasChanges == true && row.VisitName?.HasChanges != true)
            {
                yield return Phone(paired, row.Id, KnownName(row));
                continue;
            }
            var from = row.VisitName?.ArrivalMs ?? row.StartMs;
            var until = row.VisitName?.DepartureMs ?? row.EndMs;
            var coordinate = row.VisitName?.Position ?? (row.Latitude is { } lat && row.Longitude is { } lon ? new(lat, lon) : null);
            yield return new(Entry(row.Id, from, until, KnownName(row) ?? paired?.ReusedName, paired != null ? "matched" : "google"),
                Normalize(coordinate), paired?.Id);
        }
        foreach (var stop in phone.Values)
            yield return Phone(stop, null, null);
        foreach (var visit in manual)
            yield return new(Entry($"manual-{visit.Id:N}", visit.StartMs, visit.EndMs, visit.Name, "manual"),
                Normalize(new(visit.Latitude, visit.Longitude)));

        string? KnownName(GoogleTimelineRecord row) => row.VisitName?.Name ?? LocationPlaceNames.Imported(row, places) ?? row.PlaceName;

        Visit Phone(LocationActivityInterval stop, string? companion, string? otherName) => new(
            Entry(stop.Id, stop.VisitName?.ArrivalMs ?? stop.StartMs, stop.VisitName?.DepartureMs ?? stop.EndMs,
                stop.VisitName?.Name ?? stop.ReusedName ?? otherName, companion == null ? "phone" : "matched"),
            Normalize(stop.VisitName?.Position ?? stop.Path.FirstOrDefault()), companion);

        VisitMapEntry Entry(string id, long from, long until, string? name, string source) =>
            new(id, day, from, until > from ? until : null, Caption(name), source);
    }

    static ActivityCoordinate? Normalize(ActivityCoordinate? pin) =>
        pin is { Latitude: >= -90 and <= 90, Longitude: >= -180 and <= 180 }
            ? pin.Longitude == 180 ? pin with { Longitude = -180 } : pin
            : null;

    static string? Caption(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (name.Length <= CaptionLength) return name;
        var end = CaptionLength - 1;
        return name[..(char.IsHighSurrogate(name[end - 1]) ? end - 1 : end)] + "…";
    }
}
