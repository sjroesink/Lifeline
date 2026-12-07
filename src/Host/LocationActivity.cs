using System.Text.Json.Serialization;

namespace Life;

internal sealed record ActivityCoordinate(double Latitude, double Longitude);
internal sealed record LocationStopEdge(PhoneLocationPoint Before, PhoneLocationPoint After);

internal sealed record LocationActivityInterval(string Id, string Kind, long StartMs, long EndMs,
    IReadOnlyList<ActivityCoordinate> Path, long? ArrivalAfterMs = null, long? DepartureBeforeMs = null,
    double? DistanceMeters = null, VisitName? VisitName = null, TripMode? TripMode = null,
    [property: JsonIgnore] Guid? EndPointId = null, string? ReusedName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LocationTravelEstimate? TravelEstimate = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? StartOffsetMinutes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? EndOffsetMinutes = null,
    [property: JsonIgnore] LocationStopEdge? ArrivalEdge = null,
    [property: JsonIgnore] LocationStopEdge? DepartureEdge = null);

internal static class LocationActivity
{
    const double StopRadiusMeters = 100;
    const float MaximumAccuracyMeters = 50;
    const long MinimumStayMs = 5 * 60_000;
    const double MinimumTripDisplacementMeters = 150;

    internal static IReadOnlyList<LocationActivityInterval> Infer(IReadOnlyList<PhoneLocationPoint> points,
        IReadOnlyList<VisitNameRow> names, IReadOnlyList<TripModeRow> modes, long start, long end,
        IReadOnlyList<ReusablePlaceName>? reusableNames = null, bool includeTravel = true)
    {
        var result = new List<LocationActivityInterval>();
        var anchoredNames = names.ToDictionary(x => (x.DeviceId, x.PointId), x => x.Value);
        var anchoredModes = modes.ToLookup(x => (x.DeviceId, x.PointId));
        var places = reusableNames ?? [];
        var segment = new List<PhoneLocationPoint>();
        PhoneLocationPoint? previous = null;
        foreach (var point in points)
        {
            if (point.ImportedGpx) continue;
            var sameTrack = previous is not null && previous.DeviceId == point.DeviceId && previous.SessionId == point.SessionId;
            if (!sameTrack || point.GapBefore || !Usable(point))
            {
                ReadSegment(segment, start, end, anchoredNames, anchoredModes, places, result, includeTravel);
                segment.Clear();
            }
            if (includeTravel && sameTrack && point.GapBefore && previous is { Mock: false } && !point.Mock &&
                point.ObservedAt > previous.ObservedAt && Overlaps(previous.ObservedAt, point.ObservedAt, start, end))
                result.Add(new(Key("gap", point), "gap", previous.ObservedAt, point.ObservedAt, []));
            if (Usable(point))
                segment.Add(point);
            previous = point;
        }
        ReadSegment(segment, start, end, anchoredNames, anchoredModes, places, result, includeTravel);
        var applied = result.Where(item => item.VisitName != null).Select(item => item.VisitName!.Id).ToHashSet();
        foreach (var name in names)
        {
            var value = name.Value;
            if (value.HasChanges && !applied.Contains(value.Id) &&
                Overlaps(name.ArrivalMs ?? name.StartMs, name.DepartureMs ?? name.EndMs, start, end))
                result.Add(new(value.Id, "stop", name.StartMs, name.EndMs, [new(name.Latitude, name.Longitude)], VisitName: value,
                    ReusedName: LocationPlaceNames.Pinned(value, name.StartMs, places)));
        }
        var appliedModes = result.Where(item => item.TripMode != null).Select(item => item.TripMode!.Id).ToHashSet();
        foreach (var mode in modes)
        {
            if (mode.Mode != null && Overlaps(mode.StartMs, mode.EndMs, start, end) && !appliedModes.Contains(mode.Value.Id))
                result.Add(new(mode.Value.Id, "trip", mode.StartMs, mode.EndMs, [], TripMode: mode.Value));
        }
        return result.OrderBy(item => item.VisitName?.ArrivalMs ?? item.StartMs).ThenBy(item => item.Id, StringComparer.Ordinal).ToArray();
    }

    static void ReadSegment(List<PhoneLocationPoint> points, long start, long end,
        IReadOnlyDictionary<(Guid Device, Guid Point), VisitName> names, ILookup<(Guid Device, Guid Point), TripModeRow> modes,
        IReadOnlyList<ReusablePlaceName> places, List<LocationActivityInterval> result, bool includeTravel)
    {
        if (points.Count < 2)
            return;

        var tripStart = 0;
        var pointIndices = modes.Count == 0 ? null : points.Select((point, index) => (point.Id, index))
            .ToDictionary(item => item.Id, item => item.index);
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
                var best = anchor;
                VisitName? label = null;
                for (var i = first; i <= last; i++)
                {
                    if (points[i].AccuracyMeters < best.AccuracyMeters)
                        best = points[i];
                    if (label?.HasChanges != true &&
                        names.TryGetValue((points[i].DeviceId, points[i].Id), out var candidate))
                        label = candidate;
                }
                if (Overlaps(label?.ArrivalMs ?? anchor.ObservedAt, label?.DepartureMs ?? points[last].ObservedAt, start, end))
                    result.Add(new(Key("stop", anchor), "stop", anchor.ObservedAt, points[last].ObservedAt,
                        [Position(best)], first > 0 ? points[first - 1].ObservedAt : null,
                        next < points.Count ? points[next].ObservedAt : null, VisitName: label,
                        ReusedName: LocationPlaceNames.Observed(points, first, last, label, places),
                        StartOffsetMinutes: Offset(anchor), EndOffsetMinutes: Offset(points[last]),
                        ArrivalEdge: first > 0 ? new(points[first - 1], anchor) : null,
                        DepartureEdge: next < points.Count ? new(points[last], points[next]) : null));
                tripStart = last;
            }
            first = next;
        }
        AddTrip(tripStart, points.Count - 1);

        void AddTrip(int from, int to)
        {
            if (!includeTravel || from >= to || !Overlaps(points[from].ObservedAt, points[to].ObservedAt, start, end))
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
            TripMode? mode = null;
            if (pointIndices != null)
                for (var i = from; i < to && mode?.Mode == null; i++)
                {
                    var point = points[i];
                    var matching = modes[(point.DeviceId, point.Id)]
                        .FirstOrDefault(candidate => pointIndices.TryGetValue(candidate.EndPointId, out var endIndex)
                            && endIndex > i && endIndex <= to);
                    if (matching != null)
                        mode = matching.Value;
                }
            result.Add(new(Key("trip", points[from]), "trip", points[from].ObservedAt, points[to].ObservedAt,
                points.Skip(from).Take(to - from + 1).Select(Position).ToArray(), DistanceMeters: distance,
                TripMode: mode, EndPointId: points[to].Id, TravelEstimate: LocationTravelEstimate.From(points, from, to),
                StartOffsetMinutes: Offset(points[from]), EndOffsetMinutes: Offset(points[to])));
        }
    }

    static bool Overlaps(long first, long last, long start, long end) => first < end && Math.Max(last, first + 1) > start;
    static bool Usable(PhoneLocationPoint point) => !point.Mock && point.AccuracyMeters is >= 0 and <= MaximumAccuracyMeters;
    static string Key(string kind, PhoneLocationPoint point) => $"{kind}-{point.DeviceId:N}-{point.Id:N}";
    static ActivityCoordinate Position(PhoneLocationPoint point) => new(point.Latitude, point.Longitude);
    static int? Offset(PhoneLocationPoint point) =>
        point.Zone != null && TimeZoneInfo.TryFindSystemTimeZoneById(point.Zone, out var zone)
            ? (int)zone.GetUtcOffset(DateTimeOffset.FromUnixTimeMilliseconds(point.ObservedAt)).TotalMinutes
            : null;

    static double Distance(PhoneLocationPoint left, PhoneLocationPoint right) =>
        LocationPlaceNames.Distance(left.Latitude, left.Longitude, right.Latitude, right.Longitude);
}
