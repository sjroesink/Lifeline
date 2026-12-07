using System.Data;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Life;

internal sealed record PhoneLocationPoint(Guid Id, Guid DeviceId, Guid SessionId, long ObservedAt,
    double Latitude, double Longitude, float? AccuracyMeters, bool GapBefore, bool Mock,
    [property: JsonIgnore] long ElapsedNanos = 0, [property: JsonIgnore] string? Zone = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ImportedGpx = false);

internal sealed record LocationTimelineDay(DateOnly Day, string Zone, bool LocalBasemap,
    IReadOnlyList<GoogleTimelineRecord> Google, IReadOnlyList<PhoneLocationPoint> Phone,
    IReadOnlyList<LocationActivityInterval> PhoneActivity, bool Truncated, bool CanEditVisitNames, bool CanEditLocationCorrections,
    IReadOnlyList<ManualLocationVisit> ManualVisits, bool CanManageManualVisits = false, LocationDayNavigation? Navigation = null,
    bool CanEraseGoogleRecords = false, IReadOnlyList<LocationHourPresence>? Hours = null,
    IReadOnlyList<ManualLocationTrip>? ManualTrips = null, bool CanManageManualTrips = false,
    IReadOnlyList<LocationVisitMatch>? VisitMatches = null, IReadOnlyList<LocationTripMatch>? TripMatches = null)
{
    public bool CanEditVisitPosition => CanEditLocationCorrections;
    public bool CanSaveVisitNameWithPosition => CanEditVisitNames && CanEditVisitPosition;
    public bool CanReuseVisitNames => CanEditVisitNames;
    public bool HasLocationCalendar => true;
    public bool HasNearbyVisitSearch => true;
    public bool HasNearbyVisitSearchRadius => true;
    public bool HasTripSearch => true;
    public bool HasSavedPlaces => true;
    public bool HasSavedPlaceRadius => true;
    public bool HasSavedPlaceSummary => true;
    public bool HasTravelSummary => true;
    public bool HasVisitMap => true;
}

internal sealed record LocationPeriodExport(DateOnly From, DateOnly To, string Zone, IAsyncEnumerable<LocationTimelineDay> Days);

internal static class LocationTimeline
{
    const int MaxPhonePoints = 10_000;
    const int MaxContextPoints = 4_000;
    const long ContextMs = (2 * 7200 + 30) * 1000L;
    const string OfflineRevisionHeader = "X-Life-Location-Revision";
    static readonly string OfflineRevisionSeed = Guid.NewGuid().ToString("N");

    internal static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/location-history/day", Day);
        api.MapGet("/location-history/export-period", ExportPeriod).Produces<LocationPeriodExport>().Produces(400)
            .WithDescription("Streams up to 31 local calendar days in one owner-authorized database snapshot.");
        api.MapGet("/location-history/basemap.pmtiles", Basemap).WithBinaryDownload("application/octet-stream").Produces(404);
        LocationCalendar.Map(api);
        LocationSearch.Map(api);
        LocationPlaceDirectory.Map(api);
        LocationPlaceSummary.Map(api);
        LocationTripSearch.Map(api);
        LocationTravelSummary.Map(api);
        LocationVisitMap.Map(api);
        LocationVisitNames.Map(api);
        LocationTripModes.Map(api);
        ManualLocationVisits.Map(api);
        ManualLocationTrips.Map(api);
        GoogleTimelineErasure.Map(api);
    }

    internal static void MapMobile(RouteGroupBuilder mobile)
    {
        mobile.MapGet("/location-history/day", MobileDay).ExcludeFromDescription();
        mobile.MapGet("/location-history/export-period", MobileExportPeriod).ExcludeFromDescription();
        LocationCalendar.MapMobile(mobile);
        LocationSearch.MapMobile(mobile);
        LocationPlaceDirectory.MapMobile(mobile);
        LocationPlaceSummary.MapMobile(mobile);
        LocationTripSearch.MapMobile(mobile);
        LocationTravelSummary.MapMobile(mobile);
        LocationVisitMap.MapMobile(mobile);
        LocationVisitNames.MapMobile(mobile);
        LocationTripModes.MapMobile(mobile);
        ManualLocationVisits.MapMobile(mobile);
        ManualLocationTrips.MapMobile(mobile);
        GoogleTimelineErasure.MapMobile(mobile);
    }

    static async Task<LocationTimelineDay> Day(DateOnly day, string? visit, TimeZoneInfo zone, IConfiguration cfg,
        NpgsqlDataSource db, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var report = await Read(day, visit, zone, HasLocalBasemap(cfg), true, true, c, tx, ct, includeOverview: true);
        await tx.CommitAsync(ct);
        return report with { CanManageManualVisits = true, CanManageManualTrips = true, CanEraseGoogleRecords = true };
    }

    static LocationPeriodExport ExportPeriod(DateOnly from, DateOnly to, TimeZoneInfo zone, NpgsqlDataSource db, CancellationToken ct)
    {
        ValidateExportPeriod(from, to, zone);
        return new(from, to, zone.Id, ExportDays(from, to, zone, db, ct));
    }

    static void ValidateExportPeriod(DateOnly from, DateOnly to, TimeZoneInfo zone)
    {
        if (to.DayNumber - from.DayNumber is < 0 or >= 31)
            throw new ArgumentException("Choose a period of up to 31 calendar days.");
        RouteTracks.Bounds(from, to, zone);
    }

    static async IAsyncEnumerable<LocationTimelineDay> ExportDays(DateOnly from, DateOnly to, TimeZoneInfo zone,
        NpgsqlDataSource db, [EnumeratorCancellation] CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var snapshot = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await foreach (var day in ReadExportDays(from, to, zone, connection, snapshot, ct))
            yield return day;
        await snapshot.CommitAsync(ct);
    }

    static async IAsyncEnumerable<LocationTimelineDay> ReadExportDays(DateOnly from, DateOnly to, TimeZoneInfo zone,
        NpgsqlConnection connection, NpgsqlTransaction snapshot, [EnumeratorCancellation] CancellationToken ct)
    {
        for (var day = from; day <= to; day = day.AddDays(1))
            yield return await Read(day, null, zone, false, false, false, connection, snapshot, ct);
    }

    static async Task MobileExportPeriod(DateOnly from, DateOnly to, HttpContext context, TimeZoneInfo zone,
        NpgsqlDataSource db, IOptions<JsonOptions> json, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var snapshot = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var grant = await MobileDevices.Access(context, connection, snapshot);
        if (grant == null || !grant.LocationHistoryAccess)
        {
            context.Response.StatusCode = grant == null ? StatusCodes.Status401Unauthorized : StatusCodes.Status403Forbidden;
            return;
        }

        ValidateExportPeriod(from, to, zone);
        context.Response.ContentType = "application/x-ndjson; charset=utf-8";
        await foreach (var day in ReadExportDays(from, to, zone, connection, snapshot, ct))
        {
            await JsonSerializer.SerializeAsync(context.Response.Body, day, json.Value.SerializerOptions, ct);
            await context.Response.WriteAsync("\n", ct);
        }
        await snapshot.CommitAsync(ct);
        // A complete set of day records can still precede a failed transaction or response.
        await context.Response.WriteAsync("{\"complete\":true}\n", ct);
    }

    static async Task<IResult> MobileDay(DateOnly day, string? visit, HttpContext context, TimeZoneInfo zone,
        NpgsqlDataSource db, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var grant = await MobileDevices.Access(context, c, tx);
        if (grant == null) return Results.Unauthorized();
        if (!grant.LocationHistoryAccess) return Results.StatusCode(403);
        var report = await Read(day, visit, zone, false, grant.LocationNameEdit, grant.LocationCorrectionEdit, c, tx, ct, includeOverview: true);
        // These registries only grow within a live installation. A restart also invalidates saved copies after recovery.
        var counts = await c.ExecuteScalarAsync<string>(new CommandDefinition($"""
            SELECT concat_ws(':', (SELECT count(*) FROM erased_route_periods),
                (SELECT count(*) FROM {GoogleTimelineErasure.Table}),
                (SELECT count(*) FROM erased_manual_visits),
                (SELECT count(*) FROM {ManualLocationTrips.ErasedTable}))
            """, transaction: tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        context.Response.Headers[OfflineRevisionHeader] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(OfflineRevisionSeed + ":" + counts)));
        return Results.Ok(report with
        {
            CanManageManualVisits = grant.LocationManualEdit,
            CanManageManualTrips = grant.LocationManualTripEdit,
            CanEraseGoogleRecords = grant.GoogleTimelineErase
        });
    }

    internal static async Task<LocationTimelineDay> Read(DateOnly day, string? visit, TimeZoneInfo zone,
        bool localBasemap, bool canEditNames, bool canEditCorrections,
        NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct, bool includeOverview = false)
    {
        if (visit != null && !LocationSearch.IsVisitId(visit) && !LocationSearch.IsPhoneStopId(visit) &&
            !LocationVisitNames.IsNameId(visit) && ManualLocationVisits.FocusId(visit) == null &&
            ManualLocationTrips.FocusId(visit) == null && !LocationTripSearch.IsPhoneTripId(visit) &&
            !LocationTripModes.IsCorrectionId(visit))
            throw new ArgumentException("Invalid location timeline identifier.");
        var (start, end) = RouteTracks.Bounds(day, day, zone);
        var google = await GoogleTimelineImport.ReadDay(day, zone, start, end, c, tx, ct, visit);
        var (manualVisits, manualTruncated) = await ManualLocationVisits.ReadDay(start, end, visit, c, tx, ct);
        var (manualTrips, tripsTruncated) = await ManualLocationTrips.ReadDay(start, end, visit, c, tx, ct);
        var (phones, truncated) = await ReadPhones(start, end, c, tx, ct);
        var phone = new List<PhoneLocationPoint>();
        var previousInDay = false;
        foreach (var point in phones)
        {
            if (point.ObservedAt < start || point.ObservedAt >= end)
            {
                previousInDay = false;
                continue;
            }
            phone.Add(previousInDay ? point : point with { GapBefore = true });
            previousInDay = true;
        }
        var names = await LocationVisitNames.PhoneNames(start - ContextMs, end + ContextMs, c, tx, ct);
        var modes = await LocationTripModes.PhoneModes(start - ContextMs, end + ContextMs, c, tx, ct);
        var places = await LocationPlaceNames.Read(end, c, tx, ct);
        var placeOverflow = places.Count > LocationPlaceNames.MaximumPlaces;
        if (placeOverflow) places = [];
        var activity = LocationActivity.Infer(truncated ? [] : phones, names, modes, start, end, places);
        var matchSources = includeOverview && !google.Truncated && !truncated;
        return new(day, zone.Id, localBasemap, places.Count == 0 ? google.Records : google.Records
                .Select(row => row with { ReusedName = LocationPlaceNames.Imported(row, places) }).ToArray(),
            phone.Count > MaxPhonePoints ? phone.Take(MaxPhonePoints).Select(point => point with { GapBefore = true }).ToArray() : phone,
            activity,
            google.Truncated || truncated || placeOverflow || manualTruncated || tripsTruncated,
            canEditNames, canEditCorrections, manualVisits,
            Navigation: includeOverview ? await LocationDayNavigation.Read(start, end, zone, c, tx, ct) : null,
            Hours: includeOverview ? await LocationCalendar.ReadHours(start, end, c, tx, ct) : null,
            ManualTrips: manualTrips,
            VisitMatches: matchSources ? LocationVisitMatch.Find(google.Records, activity) : [],
            TripMatches: matchSources ? LocationTripMatch.Find(google.Records, activity) : []);
    }

    internal static async Task<IReadOnlyList<LocationActivityInterval>> ReadPhoneStops(DateOnly day, TimeZoneInfo zone,
        IReadOnlyList<ReusablePlaceName> places, NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct) =>
        (await ReadPhoneStopEvidence(day, zone, places, c, tx, ct)).Stops;

    internal static async Task<(IReadOnlyList<LocationActivityInterval> Stops, bool Truncated)> ReadPhoneStopEvidence(DateOnly day, TimeZoneInfo zone,
        IReadOnlyList<ReusablePlaceName> places, NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct)
    {
        var (start, end) = RouteTracks.Bounds(day, day, zone);
        var (phones, truncated) = await ReadPhones(start, end, c, tx, ct);
        var names = await LocationVisitNames.PhoneNames(start - ContextMs, end + ContextMs, c, tx, ct);
        return (LocationActivity.Infer(truncated ? [] : phones, names, [], start, end, places, includeTravel: false), truncated);
    }

    internal static async Task<(IReadOnlyList<LocationActivityInterval> Trips, bool Truncated)> ReadPhoneTrips(DateOnly day,
        TimeZoneInfo zone, NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct)
    {
        var (start, end) = RouteTracks.Bounds(day, day, zone);
        var (phones, truncated) = await ReadPhones(start, end, c, tx, ct);
        var modes = await LocationTripModes.PhoneModes(start - ContextMs, end + ContextMs, c, tx, ct);
        var trips = LocationActivity.Infer(truncated ? [] : phones, [], modes, start, end)
            .Where(item => item.Kind == "trip").ToArray();
        return (trips, truncated);
    }

    static async Task<(IReadOnlyList<PhoneLocationPoint> Points, bool Truncated)> ReadPhones(long start, long end,
        NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct)
    {
        var phones = (await c.QueryAsync<PhoneLocationPoint>(new CommandDefinition($"""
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
                latitude,longitude,accuracy_meters AS AccuracyMeters,{RouteTracks.TrackGap} AS GapBefore,
                mock,elapsed_nanos AS ElapsedNanos,zone,{GpxRouteImport.Imported} AS ImportedGpx
            FROM ordered ORDER BY device_id,session_id,elapsed_nanos,id
            """, new { start, end, earliest = start - ContextMs, latest = end + ContextMs,
                limit = MaxPhonePoints + 1, contextLimit = MaxContextPoints + 1 }, tx, cancellationToken: ct))).AsList();
        var before = 0;
        var after = 0;
        var during = 0;
        foreach (var point in phones)
        {
            if (point.ObservedAt < start) before++;
            else if (point.ObservedAt >= end) after++;
            else during++;
        }
        // A cap can drop points out of acquisition order after a clock reversal. Use points only in that case.
        return (phones, during > MaxPhonePoints || before > MaxContextPoints || after > MaxContextPoints);
    }

    static FileInfo BasemapFile(IConfiguration cfg) => new(cfg["BASEMAP_FILE"] is { Length: > 0 } path ? path : "/maps/basemap.pmtiles");
    internal static bool HasLocalBasemap(IConfiguration cfg) => BasemapFile(cfg).Exists;

    static IResult Basemap(IConfiguration cfg)
    {
        var file = BasemapFile(cfg);
        return file.Exists && file.Length >= 127
            ? Results.File(file.FullName, "application/octet-stream", lastModified: file.LastWriteTimeUtc, enableRangeProcessing: true)
            : Results.NotFound();
    }
}
