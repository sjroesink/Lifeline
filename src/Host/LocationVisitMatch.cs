namespace Life;

internal sealed record LocationVisitMatch(string GoogleVisitId, string PhoneStopId)
{
    const long MinimumOverlapMs = 5 * 60_000;
    const double MaximumDistanceMeters = 75;

    internal static IReadOnlyList<LocationVisitMatch> Find(IReadOnlyList<GoogleTimelineRecord> google,
        IReadOnlyList<LocationActivityInterval> phone)
    {
        var imported = google.Where(visit => visit.Kind == "visit").Select(visit =>
            new LocationMatchCandidate(visit.Id, visit.VisitName?.ArrivalMs ?? visit.StartMs, visit.VisitName?.DepartureMs ?? visit.EndMs,
                visit.VisitName?.Position ?? (visit.Latitude is double latitude && visit.Longitude is double longitude
                    ? new(latitude, longitude) : null)))
            .Where(item => item.Origin != null);
        var observed = phone.Where(stop => stop.Kind == "stop" && stop.Path.Count == 1).Select(stop =>
            new LocationMatchCandidate(stop.Id, stop.VisitName?.ArrivalMs ?? stop.StartMs, stop.VisitName?.DepartureMs ?? stop.EndMs,
                stop.VisitName?.Position ?? stop.Path[0]));
        return LocationMatching.Find(imported, observed, MinimumOverlapMs, minimumCoveragePercent: 50,
                (visit, stop) => LocationMatching.Near(visit.Origin!, stop.Origin!, MaximumDistanceMeters))
            .Select(pair => new LocationVisitMatch(pair.GoogleId, pair.PhoneId)).ToArray();
    }
}
