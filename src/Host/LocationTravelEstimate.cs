namespace Life;

internal sealed record LocationTravelLeg(long StartMs, long EndMs, string? Mode);
internal sealed record LocationTravelEstimate(int Version, string? Mode, bool Mixed,
    IReadOnlyList<LocationTravelLeg> Legs, bool Truncated)
{
    const int CurrentVersion = 1;
    const int MaxVisibleLegs = 64;

    internal static LocationTravelEstimate From(List<PhoneLocationPoint> points, int first, int last)
    {
        var legs = new List<LocationTravelLeg>();
        var known = new HashSet<string>(StringComparer.Ordinal);
        var unknown = false;
        var truncated = false;
        LocationTravelLeg? current = null;
        for (var index = first + 1; index <= last; index++)
        {
            var before = points[index - 1];
            var after = points[index];
            var mode = Classify(before, after);
            if (mode == null) unknown = true;
            else known.Add(mode);

            if (current != null && current.Mode == mode)
                current = current with { EndMs = after.ObservedAt };
            else
            {
                if (current != null) Add(current);
                current = new(before.ObservedAt, after.ObservedAt, mode);
            }
        }
        if (current != null) Add(current);
        return new(CurrentVersion, !unknown && known.Count == 1 ? known.Single() : null, known.Count > 1, legs, truncated);

        void Add(LocationTravelLeg leg)
        {
            if (legs.Count < MaxVisibleLegs) legs.Add(leg);
            else truncated = true;
        }
    }

    static string? Classify(PhoneLocationPoint before, PhoneLocationPoint after)
    {
        var seconds = (after.ElapsedNanos - before.ElapsedNanos) / 1e9;
        if (seconds is <= 0 or > 180 || before.AccuracyMeters is not { } firstError || after.AccuracyMeters is not { } lastError)
            return null;

        var distance = LocationPlaceNames.Distance(before.Latitude, before.Longitude, after.Latitude, after.Longitude);
        var error = firstError + lastError;
        var lower = (distance - error) / seconds;
        var upper = (distance + error) / seconds;
        return (lower, upper) switch
        {
            (>= 0.6, < 2.2) => "WALKING",
            (>= 2.2, < 8) => "CYCLING",
            (>= 8, <= 100) => "VEHICLE",
            _ => null,
        };
    }
}
