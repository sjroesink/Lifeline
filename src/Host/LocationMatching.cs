namespace Life;

internal sealed record LocationMatchCandidate(string Id, long Start, long End, ActivityCoordinate? Origin,
    ActivityCoordinate? Destination = null);

internal static class LocationMatching
{
    const int MaximumComparisons = 100_000;

    internal static IReadOnlyList<(string GoogleId, string PhoneId)> Find(IEnumerable<LocationMatchCandidate> google,
        IEnumerable<LocationMatchCandidate> phone, long minimumOverlapMs, int minimumCoveragePercent,
        Func<LocationMatchCandidate, LocationMatchCandidate, bool> matchesEvidence)
    {
        var imported = google.Where(item => item.End - item.Start >= minimumOverlapMs).OrderBy(item => item.Start).ToArray();
        if (imported.Length == 0) return [];
        var observed = phone.Where(item => item.End - item.Start >= minimumOverlapMs).OrderBy(item => item.Start);
        var matches = new List<(string GoogleId, string PhoneId)>();
        var googleCounts = new Dictionary<string, int>();
        var phoneCounts = new Dictionary<string, int>();
        var comparisons = 0;
        var first = 0;
        foreach (var measurement in observed)
        {
            while (first < imported.Length && imported[first].End - measurement.Start < minimumOverlapMs)
                first++;
            for (var index = first; index < imported.Length && measurement.End - imported[index].Start >= minimumOverlapMs; index++)
            {
                if (++comparisons > MaximumComparisons) return [];
                var previous = imported[index];
                var overlap = Math.Min(previous.End, measurement.End) - Math.Max(previous.Start, measurement.Start);
                var longer = Math.Max(previous.End - previous.Start, measurement.End - measurement.Start);
                if (overlap < minimumOverlapMs || overlap * 100 < longer * minimumCoveragePercent || !matchesEvidence(previous, measurement))
                    continue;
                matches.Add((previous.Id, measurement.Id));
                googleCounts[previous.Id] = googleCounts.GetValueOrDefault(previous.Id) + 1;
                phoneCounts[measurement.Id] = phoneCounts.GetValueOrDefault(measurement.Id) + 1;
            }
        }
        // A likely pairing requires an unambiguous counterpart on both sides.
        return matches.Where(pair => googleCounts[pair.GoogleId] == 1 && phoneCounts[pair.PhoneId] == 1).ToArray();
    }

    internal static bool Near(ActivityCoordinate first, ActivityCoordinate last, double maximumMeters) =>
        LocationPlaceNames.Distance(first.Latitude, first.Longitude, last.Latitude, last.Longitude) <= maximumMeters;
}
