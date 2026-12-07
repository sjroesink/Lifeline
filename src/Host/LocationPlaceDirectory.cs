using System.Data;
using Dapper;
using Npgsql;

namespace Life;

internal sealed record SavedLocationPlace(Guid Id, string Name, string VisitId, DateOnly Day, int? RadiusMeters);
internal sealed record LocationPlaceDirectoryReport(IReadOnlyList<SavedLocationPlace> Places);

internal static class LocationPlaceDirectory
{
    const string Path = "/location-history/places";
    internal sealed record PlaceReference(string? PlaceId, double? Latitude, double? Longitude, int RadiusMeters)
    {
        internal LocationSearchCenter? Center => Latitude is { } lat && Longitude is { } lon ? new(lat, lon, RadiusMeters) : null;
    }
    sealed record DirectoryRow(Guid Id, string Name, string VisitId, long StartMs, int? RadiusMeters);

    internal static void Map(RouteGroupBuilder owner) => owner.MapGet(Path, Owner);
    internal static void MapMobile(RouteGroupBuilder mobile) => mobile.MapGet(Path, Mobile).ExcludeFromDescription();

    static async Task<LocationPlaceDirectoryReport> Owner(TimeZoneInfo zone, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        return await Read(zone, connection, null, ct);
    }

    static async Task<IResult> Mobile(HttpContext context, TimeZoneInfo zone, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var grant = await MobileDevices.Access(context, connection, tx);
        if (grant == null) return Results.Unauthorized();
        if (!grant.LocationHistoryAccess) return Results.StatusCode(403);
        var report = await Read(zone, connection, tx, ct);
        await tx.CommitAsync(ct);
        return Results.Ok(report);
    }

    static async Task<LocationPlaceDirectoryReport> Read(TimeZoneInfo zone, NpgsqlConnection connection,
        NpgsqlTransaction? tx, CancellationToken ct)
    {
        var rows = await connection.QueryAsync<DirectoryRow>(new CommandDefinition("""
            SELECT n.id,n.name,coalesce(n.google_id,'named-'||replace(n.id::text,'-','')) AS VisitId,
                coalesce(n.arrival_ms,n.start_ms) AS StartMs,
                CASE WHEN coalesce(n.corrected_latitude,g.latitude,p.latitude) IS NOT NULL
                    THEN n.reuse_radius_meters END AS RadiusMeters
            FROM location_visit_names n
            LEFT JOIN google_timeline_records g ON g.id=n.google_id
            LEFT JOIN route_points p ON p.device_id=n.device_id AND p.id=n.point_id
            WHERE n.reuse_name ORDER BY lower(n.name),n.name,n.id LIMIT @limit
            """, new { limit = LocationPlaceNames.MaximumPlaces }, tx, cancellationToken: ct));
        return new(rows.Select(row => new SavedLocationPlace(row.Id, row.Name, row.VisitId,
            LocationSearch.DayAt(row.StartMs, zone), row.RadiusMeters)).ToArray());
    }

    internal static Task<PlaceReference?> Find(Guid id, NpgsqlConnection connection, NpgsqlTransaction tx, CancellationToken ct) =>
        connection.QuerySingleOrDefaultAsync<PlaceReference>(new CommandDefinition("""
            SELECT nullif(g.place_id,'') AS PlaceId,coalesce(n.corrected_latitude,g.latitude,p.latitude) AS Latitude,
                coalesce(n.corrected_longitude,g.longitude,p.longitude) AS Longitude,
                n.reuse_radius_meters AS RadiusMeters
            FROM location_visit_names n
            LEFT JOIN google_timeline_records g ON g.id=n.google_id
            LEFT JOIN route_points p ON p.device_id=n.device_id AND p.id=n.point_id
            WHERE n.id=@id AND n.reuse_name
            """, new { id }, tx, cancellationToken: ct));
}
