namespace Life;

internal sealed record ActivityCoordinate(double Latitude, double Longitude);

internal sealed record LocationActivityInterval(string Id, string Kind, long StartMs, long EndMs,
    IReadOnlyList<ActivityCoordinate> Path, long? ArrivalAfterMs = null, long? DepartureBeforeMs = null,
    double? DistanceMeters = null, VisitName? VisitName = null);

internal static class LocationActivity
{
    const double StopRadiusMeters = 100;
    const float MaximumAccuracyMeters = 50;
    const long MinimumStayMs = 5 * 60_000;
    const double MinimumTripDisplacementMeters = 150;

    internal static IReadOnlyList<LocationActivityInterval> Infer(IReadOnlyList<PhoneLocationPoint> points,
        IReadOnlyList<VisitNameRow> names, long start, long end)
    {
        var result = new List<LocationActivityInterval>();
        var anchoredNames = names.ToDictionary(x => (x.DeviceId, x.PointId), x => x.Value);
        var segment = new List<PhoneLocationPoint>();
        PhoneLocationPoint? previous = null;
        foreach (var point in points)
        {
            var sameTrack = previous is not null && previous.DeviceId == point.DeviceId && previous.SessionId == point.SessionId;
            if (!sameTrack || point.GapBefore || !Usable(point))
            {
                ReadSegment(segment, start, end, anchoredNames, result);
                segment.Clear();
            }
            if (sameTrack && point.GapBefore && previous is { Mock: false } && !point.Mock &&
                point.ObservedAt > previous.ObservedAt && Overlaps(previous.ObservedAt, point.ObservedAt, start, end))
                result.Add(new(Key("gap", point), "gap", previous.ObservedAt, point.ObservedAt, []));
            if (Usable(point))
                segment.Add(point);
            previous = point;
        }
        ReadSegment(segment, start, end, anchoredNames, result);
        var applied = result.Where(item => item.VisitName != null).Select(item => item.VisitName!.Id).ToHashSet();
        foreach (var name in names)
        {
            if (name.Name != null && Overlaps(name.StartMs, name.EndMs, start, end) && !applied.Contains(name.Value.Id))
                result.Add(new(name.Value.Id, "stop", name.StartMs, name.EndMs, [new(name.Latitude, name.Longitude)], VisitName: name.Value));
        }
        return result.OrderBy(item => item.StartMs).ThenBy(item => item.Id, StringComparer.Ordinal).ToArray();
    }

    static void ReadSegment(List<PhoneLocationPoint> points, long start, long end,
        IReadOnlyDictionary<(Guid Device, Guid Point), VisitName> names, List<LocationActivityInterval> result)
    {
        if (points.Count < 2)
            return;

        var tripStart = 0;
        var first = 0;
        for (var next = 1; next <= points.Count; next++)
        {
            var anchor = points[first];
            if (next < points.Count &&
                Distance(anchor, points[next]) + anchor.AccuracyMeters!.Value + points[next].AccuracyMeters!.Value <= StopRadiusMeters)
                continue;

            var last = next - 1;
            if (points[last].ObservedAt - anchor.ObservedAt >= MinimumStayMs)
            {
                AddTrip(tripStart, first);
                if (Overlaps(anchor.ObservedAt, points[last].ObservedAt, start, end))
                {
                    var best = anchor;
                    VisitName? label = null;
                    for (var i = first; i <= last; i++)
                    {
                        if (points[i].AccuracyMeters < best.AccuracyMeters)
                            best = points[i];
                        if ((label?.Name == null) && names.TryGetValue((points[i].DeviceId, points[i].Id), out var candidate))
                            label = candidate;
                    }
                    result.Add(new(Key("stop", anchor), "stop", anchor.ObservedAt, points[last].ObservedAt,
                        [Position(best)], first > 0 ? points[first - 1].ObservedAt : null,
                        next < points.Count ? points[next].ObservedAt : null, VisitName: label));
                }
                tripStart = last;
            }
            first = next;
        }
        AddTrip(tripStart, points.Count - 1);

        void AddTrip(int from, int to)
        {
            if (from >= to || !Overlaps(points[from].ObservedAt, points[to].ObservedAt, start, end))
                return;
            var distance = 0d;
            var displacement = 0d;
            for (var i = from + 1; i <= to; i++)
            {
                distance += Distance(points[i - 1], points[i]);
                displacement = Math.Max(displacement, Distance(points[from], points[i]));
            }
            if (displacement < MinimumTripDisplacementMeters)
                return;
            result.Add(new(Key("trip", points[from]), "trip", points[from].ObservedAt, points[to].ObservedAt,
                points.Skip(from).Take(to - from + 1).Select(Position).ToArray(), DistanceMeters: distance));
        }
    }

    static bool Overlaps(long first, long last, long start, long end) => first < end && last > start;
    static bool Usable(PhoneLocationPoint point) => !point.Mock && point.AccuracyMeters is >= 0 and <= MaximumAccuracyMeters;
    static string Key(string kind, PhoneLocationPoint point) => $"{kind}-{point.DeviceId:N}-{point.Id:N}";
    static ActivityCoordinate Position(PhoneLocationPoint point) => new(point.Latitude, point.Longitude);

    static double Distance(PhoneLocationPoint left, PhoneLocationPoint right)
    {
        const double radians = Math.PI / 180;
        var latitude = Math.Sin((right.Latitude - left.Latitude) * radians / 2);
        var longitude = Math.Sin((right.Longitude - left.Longitude) * radians / 2);
        var a = latitude * latitude + longitude * longitude *
            Math.Cos(left.Latitude * radians) * Math.Cos(right.Latitude * radians);
        return 12_742_000 * Math.Asin(Math.Sqrt(Math.Clamp(a, 0, 1)));
    }
}
