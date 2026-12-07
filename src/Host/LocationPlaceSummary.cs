using System.Data;
using Npgsql;

namespace Life;

internal sealed record SavedPlaceDay(DateOnly Day, string? VisitId, int Visits, long? ArrivalMs, long? DepartureMs,
    long? StayMs, bool Estimated, bool UnknownEnd, bool Erased, bool Truncated, bool HasLocationData);

internal sealed record SavedPlaceSummaryReport(DateOnly From, DateOnly To, string Zone, IReadOnlyList<SavedPlaceDay> Days);

internal static class LocationPlaceSummary
{
    const string Path = "/location-history/place-summary";
    const int MaximumDays = 31;
    sealed record Visit(string Id, long Start, long? End, bool Estimated);

    internal static void Map(RouteGroupBuilder owner) =>
        owner.MapGet(Path, Owner).Produces<SavedPlaceSummaryReport>().Produces(400).Produces(404);

    internal static void MapMobile(RouteGroupBuilder phone) =>
        phone.MapGet(Path, Mobile).ExcludeFromDescription();

    static Task<IResult> Owner(Guid place, DateOnly from, DateOnly to, TimeZoneInfo zone,
        NpgsqlDataSource db, CancellationToken ct) => Read(place, from, to, null, zone, db, ct);

    static Task<IResult> Mobile(Guid place, DateOnly from, DateOnly to, HttpContext context,
        TimeZoneInfo zone, NpgsqlDataSource db, CancellationToken ct) => Read(place, from, to, context, zone, db, ct);

    static async Task<IResult> Read(Guid place, DateOnly from, DateOnly to, HttpContext? phone, TimeZoneInfo zone,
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
        if (place == Guid.Empty || to.DayNumber - from.DayNumber is < 0 or >= MaximumDays)
            throw new ArgumentException("Choose a saved place and a period of up to 31 calendar days.");
        RouteTracks.Bounds(from, to, zone);
        var saved = await LocationPlaceDirectory.Find(place, connection, tx, ct);
        if (saved == null) return Results.NotFound();

        var dates = Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).Select(from.AddDays).ToArray();
        var bounds = dates.Select(day => RouteTracks.Bounds(day, day, zone)).ToArray();
        var coverage = await LocationCalendar.ReadWindows(bounds, connection, tx, ct);
        var days = new List<SavedPlaceDay>(dates.Length);
        for (var index = 0; index < dates.Length; index++)
        {
            var day = dates[index];
            var (start, end) = bounds[index];
            var presence = coverage[index];
            var imported = presence.Google
                ? await GoogleTimelineImport.ReadDay(day, zone, start, end, connection, tx, ct, visitsOnly: true)
                : new GoogleTimelineDay(day, zone.Id, [], false);
            var (stops, phoneTruncated) = presence.Phone && saved.Center != null
                ? await LocationTimeline.ReadPhoneStopEvidence(day, zone, [], connection, tx, ct) : ([], false);
            var (manual, manualTruncated) = presence.Manual && saved.Center != null
                ? await ManualLocationVisits.ReadDay(start, end, null, connection, tx, ct) : ([], false);
            var visits = Visits(imported.Records, stops, manual, saved);
            days.Add(Summarize(day, presence, visits, imported.Truncated || phoneTruncated || manualTruncated));
        }
        await tx.CommitAsync(ct);
        return Results.Ok(new SavedPlaceSummaryReport(from, to, zone.Id, days));
    }

    static List<Visit> Visits(IReadOnlyList<GoogleTimelineRecord> imported, IReadOnlyList<LocationActivityInterval> stops,
        IReadOnlyList<ManualLocationVisit> manual, LocationPlaceDirectory.PlaceReference saved)
    {
        var center = saved.Center;
        var pairs = LocationVisitMatch.Find(imported, stops).ToDictionary(pair => pair.GoogleVisitId, pair => pair.PhoneStopId);
        var phone = stops.Where(stop => stop.Kind == "stop").ToDictionary(stop => stop.Id);
        var visits = new List<Visit>();
        foreach (var row in imported)
        {
            var pin = row.VisitName?.Position ?? (row.Latitude is { } lat && row.Longitude is { } lon ? new(lat, lon) : null);
            phone.Remove(pairs.GetValueOrDefault(row.Id) ?? "", out var paired);
            var knownIdentity = !string.IsNullOrEmpty(saved.PlaceId) && !string.IsNullOrEmpty(row.PlaceId);
            var matches = knownIdentity ? saved.PlaceId == row.PlaceId
                : Nearby(pin) || paired is { Path.Count: > 0 } && Nearby(paired.VisitName?.Position ?? paired.Path[0]);
            if (!matches) continue;
            if (paired?.VisitName is { ArrivalMs: not null } && row.VisitName?.ArrivalMs == null)
                AddStop(paired);
            else
                visits.Add(new(row.Id, row.VisitName?.ArrivalMs ?? row.StartMs,
                    row.VisitName?.DepartureMs ?? (row.EndMs > row.StartMs ? row.EndMs : null), false));
        }
        foreach (var stop in phone.Values)
            if (stop.Path.Count > 0 && Nearby(stop.VisitName?.Position ?? stop.Path[0]))
                AddStop(stop);
        foreach (var visit in manual)
            if (Nearby(new(visit.Latitude, visit.Longitude)))
                visits.Add(new($"manual-{visit.Id:N}", visit.StartMs, visit.EndMs > visit.StartMs ? visit.EndMs : null, false));
        return visits;

        bool Nearby(ActivityCoordinate? pin) => center != null && pin != null && LocationNearbyVisits.Contains(center, pin);

        void AddStop(LocationActivityInterval stop) => visits.Add(new(stop.Id, stop.VisitName?.ArrivalMs ?? stop.StartMs,
            stop.VisitName?.DepartureMs ?? stop.EndMs, stop.VisitName?.ArrivalMs == null));
    }

    static SavedPlaceDay Summarize(DateOnly day, LocationHourPresence presence, List<Visit> visits, bool truncated)
    {
        var groups = new List<Visit>();
        foreach (var visit in visits.OrderBy(item => item.Start).ThenByDescending(item => item.End).ThenBy(item => item.Id, StringComparer.Ordinal))
        {
            if (groups.Count == 0 || visit.Start >= Math.Max(groups[^1].End ?? 0, groups[^1].Start + 1))
            {
                groups.Add(visit);
                continue;
            }
            var current = groups[^1];
            if (visit.End is { } finish && (current.End == null || finish > current.End))
                groups[^1] = current with { End = finish, Estimated = current.Estimated || visit.Estimated };
        }
        var start = presence.StartMs;
        var end = presence.EndMs;
        var intervals = groups.Where(group => group.End != null).ToArray();
        return new(day, groups.FirstOrDefault()?.Id, groups.Count,
            groups.Where(group => group.Start >= start).Select(group => (long?)group.Start).Min(),
            intervals.Where(group => group.End > start && group.End <= end).Select(group => group.End).Max(),
            intervals.Length == 0 ? null : intervals.Sum(group => Math.Max(0, Math.Min(end, group.End!.Value) - Math.Max(start, group.Start))),
            groups.Any(group => group.Estimated), groups.Any(group => group.End == null),
            presence.Erased, truncated, presence.Google || presence.Phone || presence.Manual);
    }
}
