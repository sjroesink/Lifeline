using System.Data;
using System.Text.Json.Serialization;
using Dapper;
using Npgsql;

namespace Life;

internal sealed record PhoneLocationPoint(Guid Id, Guid DeviceId, Guid SessionId, long ObservedAt,
    double Latitude, double Longitude, float? AccuracyMeters, bool GapBefore, bool Mock,
    [property: JsonIgnore] long ElapsedNanos = 0);

internal sealed record LocationTimelineDay(DateOnly Day, string Zone, bool LocalBasemap,
    IReadOnlyList<GoogleTimelineRecord> Google, IReadOnlyList<PhoneLocationPoint> Phone,
    IReadOnlyList<LocationActivityInterval> PhoneActivity, bool Truncated, bool CanEditVisitNames, bool CanEditLocationCorrections)
{
    public bool CanEditVisitPosition => CanEditLocationCorrections;
    public bool CanReuseVisitNames => CanEditVisitNames;
    public bool HasLocationCalendar => true;
}

internal static class LocationTimeline
{
    const int MaxPhonePoints = 10_000;
    const int MaxContextPoints = 4_000;
    const long ContextMs = (2 * 7200 + 30) * 1000L;

    internal static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/location-history/day", Day);
        api.MapGet("/location-history/basemap.pmtiles", Basemap).WithBinaryDownload("application/octet-stream").Produces(404);
        LocationCalendar.Map(api);
        LocationSearch.Map(api);
        LocationVisitNames.Map(api);
        LocationTripModes.Map(api);
    }

    internal static void MapMobile(RouteGroupBuilder mobile)
    {
        mobile.MapGet("/location-history/day", MobileDay).ExcludeFromDescription();
        LocationCalendar.MapMobile(mobile);
        LocationSearch.MapMobile(mobile);
        LocationVisitNames.MapMobile(mobile);
        LocationTripModes.MapMobile(mobile);
    }

    static async Task<LocationTimelineDay> Day(DateOnly day, string? visit, TimeZoneInfo zone, IConfiguration cfg,
        NpgsqlDataSource db, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var report = await Read(day, visit, zone, BasemapFile(cfg).Exists, true, true, c, tx, ct);
        await tx.CommitAsync(ct);
        return report;
    }

    static async Task<IResult> MobileDay(DateOnly day, string? visit, HttpContext context, TimeZoneInfo zone,
        NpgsqlDataSource db, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var grant = await MobileDevices.Access(context, c, tx);
        if (grant == null) return Results.Unauthorized();
        if (!grant.LocationHistoryAccess) return Results.StatusCode(403);
        var report = await Read(day, visit, zone, false, grant.LocationNameEdit, grant.LocationCorrectionEdit, c, tx, ct);
        await tx.CommitAsync(ct);
        return Results.Ok(report);
    }

    internal static async Task<LocationTimelineDay> Read(DateOnly day, string? visit, TimeZoneInfo zone,
        bool localBasemap, bool canEditNames, bool canEditCorrections,
        NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct, IReadOnlyList<ReusablePlaceName>? reusableNames = null)
    {
        if (visit != null && !LocationSearch.IsVisitId(visit) && !LocationSearch.IsPhoneStopId(visit) && !LocationVisitNames.IsNameId(visit))
            throw new ArgumentException("Invalid visit identifier.");
        var (start, end) = RouteTracks.Bounds(day, day, zone);
        var google = await GoogleTimelineImport.ReadDay(day, zone, start, end, c, tx, ct, visit);
        var phones = (await c.QueryAsync<PhoneLocationPoint>(new CommandDefinition("""
            WITH in_day AS MATERIALIZED (
                SELECT * FROM route_points WHERE observed_ms>=@start AND observed_ms<@end
                ORDER BY observed_ms,device_id,id LIMIT @limit
            ), selected AS (
                SELECT * FROM in_day
                UNION ALL
                (SELECT * FROM route_points WHERE observed_ms>=@earliest AND observed_ms<@start
                    AND EXISTS (SELECT FROM in_day)
                    ORDER BY observed_ms DESC,device_id,id LIMIT @contextLimit)
                UNION ALL
                (SELECT * FROM route_points WHERE observed_ms>=@end AND observed_ms<@latest
                    AND EXISTS (SELECT FROM in_day)
                    ORDER BY observed_ms,device_id,id LIMIT @contextLimit)
            ), ordered AS (
                SELECT *,lag(observed_ms) OVER route_order AS previous,lag(interval_seconds) OVER route_order AS previous_interval,
                    lag(elapsed_nanos) OVER route_order AS previous_elapsed
                FROM selected
                WINDOW route_order AS (PARTITION BY device_id,session_id ORDER BY elapsed_nanos,id)
            )
            SELECT id,device_id AS DeviceId,session_id AS SessionId,observed_ms AS ObservedAt,
                latitude,longitude,accuracy_meters AS AccuracyMeters,
                (gap_before OR previous IS NULL OR observed_ms<=previous OR elapsed_nanos<=previous_elapsed
                    OR abs(observed_ms-previous-(elapsed_nanos-previous_elapsed)/1000000)>5000
                    OR observed_ms-previous>(greatest(previous_interval,interval_seconds)*2+30)*1000 OR EXISTS (
                    SELECT FROM erased_route_periods e WHERE e.start_ms<observed_ms AND e.end_ms>previous
                )) AS GapBefore,mock,elapsed_nanos AS ElapsedNanos
            FROM ordered ORDER BY device_id,session_id,elapsed_nanos,id
            """, new { start, end, earliest = start - ContextMs, latest = end + ContextMs,
                limit = MaxPhonePoints + 1, contextLimit = MaxContextPoints + 1 }, tx, cancellationToken: ct))).AsList();
        var phone = new List<PhoneLocationPoint>();
        PhoneLocationPoint? previousInDay = null;
        var before = 0;
        var after = 0;
        foreach (var point in phones)
        {
            if (point.ObservedAt < start || point.ObservedAt >= end)
            {
                if (point.ObservedAt < start) before++;
                else after++;
                previousInDay = null;
                continue;
            }
            phone.Add(previousInDay is null ? point with { GapBefore = true } : point);
            previousInDay = point;
        }
        // A cap can drop points out of acquisition order after a clock reversal. Use points only in that case.
        var dayTruncated = phone.Count > MaxPhonePoints;
        var truncated = dayTruncated || before > MaxContextPoints || after > MaxContextPoints;
        var names = await LocationVisitNames.PhoneNames(start - ContextMs, end + ContextMs, c, tx, ct);
        var modes = await LocationTripModes.PhoneModes(start - ContextMs, end + ContextMs, c, tx, ct);
        var places = reusableNames ?? await LocationPlaceNames.Read(end, c, tx, ct);
        var placeOverflow = places.Count > LocationPlaceNames.MaximumPlaces;
        if (placeOverflow) places = [];
        return new(day, zone.Id, localBasemap, places.Count == 0 ? google.Records : google.Records
                .Select(row => row with { ReusedName = LocationPlaceNames.Imported(row, places) }).ToArray(),
            dayTruncated ? phone.Take(MaxPhonePoints).Select(point => point with { GapBefore = true }).ToArray() : phone,
            LocationActivity.Infer(truncated ? [] : phones, names, modes, start, end, places),
            google.Truncated || truncated || placeOverflow,
            canEditNames, canEditCorrections);
    }

    static FileInfo BasemapFile(IConfiguration cfg) => new(cfg["BASEMAP_FILE"] is { Length: > 0 } path ? path : "/maps/basemap.pmtiles");

    static IResult Basemap(IConfiguration cfg)
    {
        var file = BasemapFile(cfg);
        return file.Exists && file.Length >= 127
            ? Results.File(file.FullName, "application/octet-stream", lastModified: file.LastWriteTimeUtc, enableRangeProcessing: true)
            : Results.NotFound();
    }
}
