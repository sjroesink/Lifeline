namespace Life;

internal sealed record LocationVisitMatch(string GoogleVisitId, string PhoneStopId)
{
    const long MinimumOverlapMs = 5 * 60_000;
    const double MaximumDistanceMeters = 75;
    const int MaximumComparisons = 100_000;

    internal static IReadOnlyList<LocationVisitMatch> Find(IReadOnlyList<GoogleTimelineRecord> google,
        IReadOnlyList<LocationActivityInterval> phone)
    {
        var imported = google.Where(visit => visit.Kind == "visit").Select(visit =>
            new Candidate(visit.Id, visit.VisitName?.ArrivalMs ?? visit.StartMs, visit.VisitName?.DepartureMs ?? visit.EndMs,
                visit.VisitName?.Position ?? (visit.Latitude is double latitude && visit.Longitude is double longitude
                    ? new(latitude, longitude) : null)))
            .Where(item => item.Position != null && item.End - item.Start >= MinimumOverlapMs)
            .OrderBy(item => item.Start).ToArray();
        if (imported.Length == 0) return [];
        var observed = phone.Where(stop => stop.Kind == "stop" && stop.Path.Count == 1).Select(stop =>
            new Candidate(stop.Id, stop.VisitName?.ArrivalMs ?? stop.StartMs, stop.VisitName?.DepartureMs ?? stop.EndMs,
                stop.VisitName?.Position ?? stop.Path[0]))
            .Where(item => item.End - item.Start >= MinimumOverlapMs).OrderBy(item => item.Start);
        var matches = new List<LocationVisitMatch>();
        var googleCounts = new Dictionary<string, int>();
        var phoneCounts = new Dictionary<string, int>();
        var comparisons = 0;
        var first = 0;
        foreach (var stop in observed)
        {
            while (first < imported.Length && imported[first].End - stop.Start < MinimumOverlapMs)
                first++;
            for (var index = first; index < imported.Length && stop.End - imported[index].Start >= MinimumOverlapMs; index++)
            {
                if (++comparisons > MaximumComparisons) return [];
                var visit = imported[index];
                var overlap = Math.Min(visit.End, stop.End) - Math.Max(visit.Start, stop.Start);
                if (overlap < MinimumOverlapMs || overlap * 2 < Math.Max(visit.End - visit.Start, stop.End - stop.Start))
                    continue;
                if (LocationPlaceNames.Distance(visit.Position!.Latitude, visit.Position.Longitude,
                    stop.Position!.Latitude, stop.Position.Longitude) > MaximumDistanceMeters)
                    continue;
                matches.Add(new(visit.Id, stop.Id));
                googleCounts[visit.Id] = googleCounts.GetValueOrDefault(visit.Id) + 1;
                phoneCounts[stop.Id] = phoneCounts.GetValueOrDefault(stop.Id) + 1;
            }
        }
        // A likely pairing requires an unambiguous counterpart on both sides.
        return matches.Where(match => googleCounts[match.GoogleVisitId] == 1 && phoneCounts[match.PhoneStopId] == 1).ToArray();
    }

    sealed record Candidate(string Id, long Start, long End, ActivityCoordinate? Position);
}
