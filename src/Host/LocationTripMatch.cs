namespace Life;

internal sealed record LocationTripMatch(string GoogleTripId, string PhoneTripId)
{
    const long MinimumOverlapMs = 2 * 60_000;
    const long MaximumEndpointTimeDifferenceMs = 5 * 60_000;
    const double MaximumEndpointDistanceMeters = 150;

    internal static IReadOnlyList<LocationTripMatch> Find(IReadOnlyList<GoogleTimelineRecord> google,
        IReadOnlyList<LocationActivityInterval> phone)
    {
        var imported = google.Where(trip => trip.Kind == "trip" && trip.Latitude != null && trip.Longitude != null &&
                trip.EndLatitude != null && trip.EndLongitude != null)
            .Select(trip => new LocationMatchCandidate(trip.Id, trip.StartMs, trip.EndMs,
                new(trip.Latitude!.Value, trip.Longitude!.Value), new(trip.EndLatitude!.Value, trip.EndLongitude!.Value)));
        var observed = phone.Where(trip => trip.Kind == "trip" && trip.Path.Count >= 2)
            .Select(trip => new LocationMatchCandidate(trip.Id, trip.StartMs, trip.EndMs, trip.Path[0], trip.Path[^1]));
        return LocationMatching.Find(imported, observed, MinimumOverlapMs, minimumCoveragePercent: 70, EndsAgree)
            .Select(pair => new LocationTripMatch(pair.GoogleId, pair.PhoneId)).ToArray();
    }

    static bool EndsAgree(LocationMatchCandidate google, LocationMatchCandidate phone) =>
        Math.Abs(google.Start - phone.Start) <= MaximumEndpointTimeDifferenceMs &&
        Math.Abs(google.End - phone.End) <= MaximumEndpointTimeDifferenceMs &&
        LocationMatching.Near(google.Origin!, phone.Origin!, MaximumEndpointDistanceMeters) &&
        LocationMatching.Near(google.Destination!, phone.Destination!, MaximumEndpointDistanceMeters);
}
