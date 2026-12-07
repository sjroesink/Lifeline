using System.Data;
using Npgsql;

namespace Life;

internal sealed record SavedPlaceDay(DateOnly Day, string? VisitId, int Visits, long? ArrivalMs, long? DepartureMs,
    long? StayMs, bool Estimated, bool UnknownEnd, bool Erased, bool Truncated, bool HasLocationData,
    SavedPlaceTransition? FirstDeparture, SavedPlaceTransition? LastArrival);

internal sealed record SavedPlaceTransition(string VisitId, DateOnly VisitDay, long FromMs, long ToMs)
{
    public bool Estimated => FromMs != ToMs;
}

internal sealed record SavedPlaceSummaryReport(DateOnly From, DateOnly To, string Zone, IReadOnlyList<SavedPlaceDay> Days,
    IReadOnlyList<SavedPlaceWeekday> Weekdays);

internal static class LocationPlaceSummary
{
    const string Path = "/location-history/place-summary";
    const int MaximumDays = 31;
    sealed record Visit(string Id, long Start, long? End, bool Estimated, SavedPlaceTransition? Arrival, SavedPlaceTransition? Departure);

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

        // A departure at local midnight belongs to the new day. Its visit may only be visible on the previous map.
        var precedingDay = from > new DateOnly(1970, 1, 1) ? 1 : 0;
        var dates = Enumerable.Range(-precedingDay, to.DayNumber - from.DayNumber + 1 + precedingDay).Select(from.AddDays).ToArray();
        var bounds = dates.Select(day => RouteTracks.Bounds(day, day, zone)).ToArray();
        var coverage = await LocationCalendar.ReadWindows(bounds, connection, tx, ct);
        var days = new List<SavedPlaceDay>(dates.Length - precedingDay);
        SavedPlaceTransition? midnightDeparture = null;
        for (var index = 0; index < dates.Length; index++)
        {
            var day = dates[index];
            var (start, end) = bounds[index];
            var presence = coverage[index];
            var imported = presence.Google
                ? await GoogleTimelineImport.ReadDay(day, zone, start, end, connection, tx, ct, kind: "visit")
                : new GoogleTimelineDay(day, zone.Id, [], false);
            var (stops, phoneTruncated) = presence.Phone && saved.Center != null
                ? await LocationTimeline.ReadPhoneStopEvidence(day, zone, [], connection, tx, ct) : ([], false);
            var (manual, manualTruncated) = presence.Manual && saved.Center != null
                ? await ManualLocationVisits.ReadDay(start, end, null, connection, tx, ct) : ([], false);
            var visits = Visits(day, imported.Records, stops, manual, saved);
            var (summary, nextMidnightDeparture) = Summarize(day, presence, visits,
                imported.Truncated || phoneTruncated || manualTruncated, midnightDeparture);
            midnightDeparture = nextMidnightDeparture;
            if (index >= precedingDay) days.Add(summary);
        }
        await tx.CommitAsync(ct);
        return Results.Ok(new SavedPlaceSummaryReport(from, to, zone.Id, days, LocationPlaceRhythm.Weekdays(days, zone)));
    }

    static List<Visit> Visits(DateOnly day, IReadOnlyList<GoogleTimelineRecord> imported, IReadOnlyList<LocationActivityInterval> stops,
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
                AddRecorded(row.Id, row.VisitName?.ArrivalMs ?? row.StartMs,
                    row.VisitName?.DepartureMs ?? (row.EndMs > row.StartMs ? row.EndMs : null));
        }
        foreach (var stop in phone.Values)
            if (stop.Path.Count > 0 && Nearby(stop.VisitName?.Position ?? stop.Path[0]))
                AddStop(stop);
        foreach (var visit in manual)
            if (Nearby(new(visit.Latitude, visit.Longitude)))
                AddRecorded($"manual-{visit.Id:N}", visit.StartMs, visit.EndMs > visit.StartMs ? visit.EndMs : null);
        return visits;

        bool Nearby(ActivityCoordinate? pin) => center != null && pin != null && LocationNearbyVisits.Contains(center, pin);

        void AddRecorded(string id, long arrival, long? departure) => visits.Add(new(id, arrival, departure, false,
            new(id, day, arrival, arrival), departure is { } time && time > arrival ? new(id, day, time, time) : null));

        void AddStop(LocationActivityInterval stop)
        {
            if (stop.VisitName?.ArrivalMs is { } arrival)
                AddRecorded(stop.Id, arrival, stop.VisitName.DepartureMs ?? stop.EndMs);
            else
                visits.Add(new(stop.Id, stop.StartMs, stop.EndMs, true,
                    Estimate(stop.Id, stop.ArrivalEdge, arriving: true), Estimate(stop.Id, stop.DepartureEdge, arriving: false)));
        }

        SavedPlaceTransition? Estimate(string id, LocationStopEdge? edge, bool arriving)
        {
            if (center == null || edge == null) return null;
            var inside = arriving ? edge.After : edge.Before;
            var outside = arriving ? edge.Before : edge.After;
            var insideDistance = LocationPlaceNames.Distance(center.Latitude, center.Longitude, inside.Latitude, inside.Longitude);
            var outsideDistance = LocationPlaceNames.Distance(center.Latitude, center.Longitude, outside.Latitude, outside.Longitude);
            return insideDistance + inside.AccuracyMeters <= center.Radius && outsideDistance - outside.AccuracyMeters > center.Radius
                ? new(id, day, edge.Before.ObservedAt, edge.After.ObservedAt) : null;
        }
    }

    static (SavedPlaceDay Day, SavedPlaceTransition? MidnightDeparture) Summarize(DateOnly day,
        LocationHourPresence presence, List<Visit> visits, bool truncated, SavedPlaceTransition? midnightDeparture)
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
            if (visit.Start == current.Start && Prefer(visit.Arrival, current.Arrival))
                current = current with { Arrival = visit.Arrival };
            if (visit.End is { } finish && (current.End == null || finish > current.End))
                current = current with { End = finish, Estimated = current.Estimated || visit.Estimated, Departure = visit.Departure };
            else if (visit.End == current.End && Prefer(visit.Departure, current.Departure))
                current = current with { Departure = visit.Departure };
            groups[^1] = current;
        }
        var start = presence.StartMs;
        var end = presence.EndMs;
        var intervals = groups.Where(group => group.End != null).ToArray();
        var daySummary = new SavedPlaceDay(day, groups.FirstOrDefault()?.Id, groups.Count,
            groups.Where(group => group.Start >= start).Select(group => (long?)group.Start).Min(),
            intervals.Where(group => group.End > start && group.End <= end).Select(group => group.End).Max(),
            intervals.Length == 0 ? null : intervals.Sum(group => Math.Max(0, Math.Min(end, group.End!.Value) - Math.Max(start, group.Start))),
            groups.Any(group => group.Estimated), groups.Any(group => group.End == null),
            presence.Erased, truncated, presence.Google || presence.Phone || presence.Manual,
            (presence.Erased ? null : midnightDeparture) ?? groups.Select(group => group.Departure).FirstOrDefault(InDay),
            groups.Select(group => group.Arrival).LastOrDefault(InDay));
        var nextMidnightDeparture = presence.Erased || truncated ? null :
            groups.Select(group => group.Departure).LastOrDefault(edge => edge != null && edge.FromMs == end && edge.ToMs == end);
        return (daySummary, nextMidnightDeparture);

        bool InDay(SavedPlaceTransition? edge) => edge != null && edge.FromMs >= start && edge.ToMs < end;

        static bool Prefer(SavedPlaceTransition? candidate, SavedPlaceTransition? current) =>
            candidate != null && (current == null || (current.Estimated && !candidate.Estimated));
    }
}
