using System.Data;
using Npgsql;

namespace Life;

internal sealed record TravelDuration(long DurationMs, long PhoneEstimateMs);
internal sealed record TravelSummaryDay(DateOnly Day, IReadOnlyDictionary<string, TravelDuration> Modes,
    bool HasLocationData, bool Erased, bool Truncated);
internal sealed record TravelSummaryGroup(int ClassifiedDays, IReadOnlyDictionary<string, long> DurationByModeMs);
internal sealed record TravelSummaryReport(DateOnly From, DateOnly To, string Zone, IReadOnlyList<TravelSummaryDay> Days,
    TravelSummaryGroup Weekdays, TravelSummaryGroup Weekend);

internal static class LocationTravelSummary
{
    const string Path = "/location-history/travel-summary";
    const string Unknown = "UNKNOWN";
    const int MaximumDays = 31;

    enum Priority { Unclassified, Classified, Explicit }
    readonly record struct Evidence(string Mode, Priority Priority, bool PhoneEstimate = false);
    readonly record struct Boundary(long At, Evidence Evidence, int Change);

    internal static void Map(RouteGroupBuilder owner) =>
        owner.MapGet(Path, Owner).Produces<TravelSummaryReport>().Produces(400);

    internal static void MapMobile(RouteGroupBuilder phone) =>
        phone.MapGet(Path, Mobile).ExcludeFromDescription();

    static Task<IResult> Owner(DateOnly from, DateOnly to, TimeZoneInfo zone, NpgsqlDataSource db, CancellationToken ct) =>
        Read(from, to, null, zone, db, ct);

    static Task<IResult> Mobile(DateOnly from, DateOnly to, HttpContext phone, TimeZoneInfo zone, NpgsqlDataSource db,
        CancellationToken ct) => Read(from, to, phone, zone, db, ct);

    static async Task<IResult> Read(DateOnly from, DateOnly to, HttpContext? phone, TimeZoneInfo zone, NpgsqlDataSource db,
        CancellationToken ct)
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
        RouteTracks.Bounds(from, to, zone);

        var dates = Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).Select(from.AddDays).ToArray();
        var bounds = dates.Select(day => RouteTracks.Bounds(day, day, zone)).ToArray();
        var coverage = await LocationCalendar.ReadWindows(bounds, connection, tx, ct, includeTripCorrections: true);
        var days = new List<TravelSummaryDay>(dates.Length);
        for (var index = 0; index < dates.Length; index++)
        {
            var day = dates[index];
            var (start, end) = bounds[index];
            var presence = coverage[index];
            var google = presence.Google
                ? await GoogleTimelineImport.ReadDay(day, zone, start, end, connection, tx, ct, kind: "trip")
                : new GoogleTimelineDay(day, zone.Id, [], false);
            var (trips, phoneTruncated) = presence.Phone
                ? await LocationTimeline.ReadPhoneTrips(day, zone, connection, tx, ct) : ([], false);
            var (manual, manualTruncated) = presence.Manual
                ? await ManualLocationTrips.ReadDay(start, end, null, connection, tx, ct) : ([], false);
            var truncated = google.Truncated || phoneTruncated || manualTruncated ||
                trips.Any(trip => trip.TripMode?.Mode == null && trip.TravelEstimate?.Truncated == true);
            days.Add(new(day, Durations(start, end, google.Records, trips, manual),
                presence.Google || presence.Phone || presence.Manual, presence.Erased, truncated));
        }
        await tx.CommitAsync(ct);
        return Results.Ok(new TravelSummaryReport(from, to, zone.Id, days,
            Compare(days.Where(day => !IsWeekend(day.Day))), Compare(days.Where(day => IsWeekend(day.Day)))));
    }

    static bool IsWeekend(DateOnly day) => day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

    static TravelSummaryGroup Compare(IEnumerable<TravelSummaryDay> days)
    {
        var classified = days.Where(day => !day.Erased && !day.Truncated && day.Modes.Keys.Any(mode => mode != Unknown)).ToArray();
        var totals = classified.SelectMany(day => day.Modes).GroupBy(entry => entry.Key)
            .ToDictionary(group => group.Key, group => group.Sum(entry => entry.Value.DurationMs));
        return new(classified.Length, totals);
    }

    static IReadOnlyDictionary<string, TravelDuration> Durations(long start, long end, IReadOnlyList<GoogleTimelineRecord> google,
        IReadOnlyList<LocationActivityInterval> phone, IReadOnlyList<ManualLocationTrip> manual)
    {
        var boundaries = new List<Boundary>();
        var pairs = LocationTripMatch.Find(google, phone).ToDictionary(pair => pair.GoogleTripId, pair => pair.PhoneTripId);
        var phoneById = phone.ToDictionary(trip => trip.Id);
        var coveredPhone = new Dictionary<string, (long Start, long End)>();
        foreach (var trip in google)
        {
            var corrected = trip.TripMode?.Mode;
            var mode = corrected ?? LocationTripModes.ImportedMode(trip.Category);
            var pairedId = pairs.GetValueOrDefault(trip.Id);
            var evidence = new Evidence(mode, Rank(mode, corrected != null));
            if (pairedId != null && phoneById.TryGetValue(pairedId, out var paired))
            {
                if (paired.TripMode?.Mode != null && corrected == null)
                {
                    AddOutside(trip.StartMs, trip.EndMs, evidence, (paired.StartMs, paired.EndMs));
                    continue;
                }
                if (paired.TripMode?.Mode == null && (corrected != null || mode != Unknown))
                    coveredPhone.Add(pairedId, (trip.StartMs, trip.EndMs));
            }
            Add(trip.StartMs, trip.EndMs, evidence);
        }
        foreach (var trip in phone)
        {
            if (trip.TripMode?.Mode is { } corrected)
            {
                Add(trip.StartMs, trip.EndMs, new(corrected, Priority.Explicit));
                continue;
            }
            if (trip.TravelEstimate == null) continue;
            foreach (var leg in trip.TravelEstimate.Legs)
            {
                var mode = leg.Mode ?? Unknown;
                var evidence = new Evidence(mode, Rank(mode, false), PhoneEstimate: leg.Mode != null);
                if (coveredPhone.TryGetValue(trip.Id, out var covered))
                    AddOutside(leg.StartMs, leg.EndMs, evidence, covered);
                else
                    Add(leg.StartMs, leg.EndMs, evidence);
            }
        }
        foreach (var trip in manual)
            Add(trip.StartMs, trip.EndMs, new(trip.Mode ?? Unknown, Rank(trip.Mode ?? Unknown, trip.Mode != null)));

        // Sweep every change in active evidence, so an instant contributes to only one mode.
        var totals = new Dictionary<string, TravelDuration>(StringComparer.Ordinal);
        var active = new Dictionary<Evidence, int>();
        var previous = start;
        foreach (var boundary in boundaries.OrderBy(boundary => boundary.At))
        {
            if (previous < boundary.At && active.Count != 0)
            {
                var priority = active.Keys.Max(evidence => evidence.Priority);
                var best = active.Keys.Where(evidence => evidence.Priority == priority);
                var mode = best.First().Mode;
                if (best.Any(evidence => evidence.Mode != mode)) mode = Unknown;
                var elapsed = boundary.At - previous;
                var estimated = mode != Unknown && best.All(evidence => evidence.PhoneEstimate) ? elapsed : 0;
                var current = totals.GetValueOrDefault(mode);
                totals[mode] = new((current?.DurationMs ?? 0) + elapsed, (current?.PhoneEstimateMs ?? 0) + estimated);
            }
            var count = active.GetValueOrDefault(boundary.Evidence) + boundary.Change;
            if (count == 0) active.Remove(boundary.Evidence);
            else active[boundary.Evidence] = count;
            previous = boundary.At;
        }
        return totals;

        void AddOutside(long first, long last, Evidence evidence, (long Start, long End) covered)
        {
            Add(first, Math.Min(last, covered.Start), evidence);
            Add(Math.Max(first, covered.End), last, evidence);
        }

        void Add(long first, long last, Evidence evidence)
        {
            var lower = Math.Max(first, start);
            var upper = Math.Min(last, end);
            if (upper <= lower) return;
            boundaries.Add(new(lower, evidence, 1));
            boundaries.Add(new(upper, evidence, -1));
        }
    }

    static Priority Rank(string mode, bool explicitMode) => explicitMode ? Priority.Explicit :
        mode == Unknown ? Priority.Unclassified : Priority.Classified;
}
