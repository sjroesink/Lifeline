using System.Text.Json.Serialization;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Life;

internal sealed record VisitName(string Id, string? Name, Guid Revision, long? ArrivalMs = null, long? DepartureMs = null,
    ActivityCoordinate? Position = null, bool ReuseName = false, int? RadiusMeters = null)
{
    [JsonIgnore]
    internal bool HasChanges => Name != null || ArrivalMs != null || Position != null;
}
internal sealed record VisitNameEdit(DateOnly Day, string VisitId, [property: JsonRequired] string? Name, Guid? Revision,
    bool? ReuseName = null, int? RadiusMeters = null);
internal sealed record VisitTimeEdit(DateOnly Day, string VisitId, [property: JsonRequired] long? ArrivalMs,
    [property: JsonRequired] long? DepartureMs, Guid? Revision);
internal sealed record VisitPositionEdit(DateOnly Day, string VisitId, [property: JsonRequired] double? Latitude,
    [property: JsonRequired] double? Longitude, Guid? Revision, string? Name = null);
internal sealed record VisitNameRow(Guid Id, Guid DeviceId, Guid PointId, long StartMs, long EndMs,
    string? Name, Guid Revision, double Latitude, double Longitude, long? ArrivalMs, long? DepartureMs,
    double? CorrectedLatitude, double? CorrectedLongitude, bool ReuseName, int RadiusMeters)
{
    internal VisitName Value => LocationVisitNames.Display(Id, Name, Revision, ArrivalMs, DepartureMs,
        CorrectedLatitude, CorrectedLongitude, ReuseName, RadiusMeters);
}

internal static class LocationVisitNames
{
    internal const string Table = "location_visit_names";
    internal const string Columns = "id,google_id,device_id,point_id,start_ms,end_ms,name,revision";
    internal const string PositionColumns = Columns + ",arrival_ms,departure_ms,corrected_latitude,corrected_longitude";
    internal const string ReuseColumns = PositionColumns + ",reuse_name,reuse_radius_meters";
    internal const string Range = "int8range(start_ms,greatest(end_ms,start_ms+1),'[)')";
    internal const string CorrectedRange = "int8range(arrival_ms,greatest(departure_ms,arrival_ms+1),'[)')";
    const string Path = "/location-history/visit-name";
    const string TimePath = "/location-history/visit-time";
    const string PositionPath = "/location-history/visit-position";

    internal static void Map(RouteGroupBuilder owner)
    {
        owner.MapPost(Path, SaveOwner).WithMetadata(new RequestSizeLimitAttribute(4096))
            .Produces<VisitName>().Produces(400).Produces(404).Produces(409);
        owner.MapPost(TimePath, SaveTimeOwner).WithMetadata(new RequestSizeLimitAttribute(4096))
            .Produces<VisitName>().Produces(400).Produces(404).Produces(409);
        owner.MapPost(PositionPath, SavePositionOwner).WithMetadata(new RequestSizeLimitAttribute(4096))
            .Produces<VisitName>().Produces(400).Produces(404).Produces(409);
    }

    internal static void MapMobile(RouteGroupBuilder phone)
    {
        phone.MapPost(Path, SaveMobile).WithMetadata(new RequestSizeLimitAttribute(4096)).ExcludeFromDescription();
        phone.MapPost(TimePath, SaveTimeMobile).WithMetadata(new RequestSizeLimitAttribute(4096)).ExcludeFromDescription();
        phone.MapPost(PositionPath, SavePositionMobile).WithMetadata(new RequestSizeLimitAttribute(4096)).ExcludeFromDescription();
    }

    internal static VisitName Display(Guid id, string? name, Guid revision, long? arrival, long? departure,
        double? latitude, double? longitude, bool reuseName, int radiusMeters) =>
        new($"named-{id:N}", name, revision, arrival, departure,
            latitude is { } lat && longitude is { } lon ? new(lat, lon) : null, reuseName,
            reuseName ? radiusMeters : null);
    internal static bool IsNameId(string? value) => NameId(value) != null;

    static Guid? NameId(string? value) => value is { Length: 38 } && value.StartsWith("named-", StringComparison.Ordinal)
        && Guid.TryParseExact(value.AsSpan(6), "N", out var id) ? id : null;

    internal static async Task<IReadOnlyList<VisitNameRow>> PhoneNames(long start, long end, NpgsqlConnection c,
        NpgsqlTransaction tx, CancellationToken ct) => (await c.QueryAsync<VisitNameRow>(new CommandDefinition($"""
            SELECT n.id, n.device_id AS DeviceId, n.point_id AS PointId, n.start_ms AS StartMs, n.end_ms AS EndMs,
                n.name,n.revision,p.latitude,p.longitude,n.arrival_ms AS ArrivalMs,n.departure_ms AS DepartureMs,
                n.corrected_latitude AS CorrectedLatitude,n.corrected_longitude AS CorrectedLongitude,n.reuse_name AS ReuseName,
                n.reuse_radius_meters AS RadiusMeters
            FROM {Table} n JOIN route_points p ON p.device_id=n.device_id AND p.id=n.point_id
            WHERE {Range} && int8range(@start,@end,'[)')
                OR (arrival_ms IS NOT NULL AND {CorrectedRange} && int8range(@start,@end,'[)'))
            ORDER BY n.start_ms,n.id
            """, new { start, end }, tx, cancellationToken: ct))).AsList();

    static Task<IResult> SaveOwner(VisitNameEdit edit, TimeZoneInfo zone, NpgsqlDataSource db, CancellationToken ct) =>
        Save(edit, null, null, null, zone, db, ct);

    static Task<IResult> SaveMobile(VisitNameEdit edit, HttpContext context, TimeZoneInfo zone, NpgsqlDataSource db,
        CancellationToken ct) => Save(edit, null, null, context, zone, db, ct);

    static Task<IResult> SaveTimeOwner(VisitTimeEdit edit, TimeZoneInfo zone, NpgsqlDataSource db, CancellationToken ct) =>
        Save(new(edit.Day, edit.VisitId, null, edit.Revision), edit, null, null, zone, db, ct);

    static Task<IResult> SaveTimeMobile(VisitTimeEdit edit, HttpContext context, TimeZoneInfo zone, NpgsqlDataSource db,
        CancellationToken ct) => Save(new(edit.Day, edit.VisitId, null, edit.Revision), edit, null, context, zone, db, ct);

    static Task<IResult> SavePositionOwner(VisitPositionEdit edit, TimeZoneInfo zone, NpgsqlDataSource db, CancellationToken ct) =>
        Save(new(edit.Day, edit.VisitId, null, edit.Revision), null, edit, null, zone, db, ct);

    static Task<IResult> SavePositionMobile(VisitPositionEdit edit, HttpContext context, TimeZoneInfo zone, NpgsqlDataSource db,
        CancellationToken ct) => Save(new(edit.Day, edit.VisitId, null, edit.Revision), null, edit, context, zone, db, ct);

    static async Task<IResult> Save(VisitNameEdit edit, VisitTimeEdit? timing, VisitPositionEdit? position, HttpContext? phone,
        TimeZoneInfo zone, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        if (phone != null)
        {
            var grant = await MobileDevices.Access(phone, c, tx);
            if (grant == null) return Results.Unauthorized();
            if (!grant.LocationHistoryAccess ||
                (timing == null && position == null ? !grant.LocationNameEdit : !grant.LocationCorrectionEdit) ||
                (position?.Name != null && !grant.LocationNameEdit))
                return Results.StatusCode(403);
        }
        var name = edit.Name?.Trim();
        if (name?.Length > 160 || name?.Any(char.IsControl) == true || string.IsNullOrEmpty(edit.VisitId) || edit.VisitId.Length > 80)
            throw new ArgumentException("Provide a visit and a name of up to 160 characters.");
        if (name == "") name = null;
        if (edit.RadiusMeters is < LocationPlaceNames.MinimumRadiusMeters or > LocationPlaceNames.MaximumRadiusMeters)
            throw new ArgumentException("Choose a saved place radius from 25 to 5000 meters.");
        if (timing != null && ((timing.ArrivalMs == null) != (timing.DepartureMs == null)
            || timing.ArrivalMs < 0 || timing.DepartureMs >= 253370764800000 || timing.DepartureMs < timing.ArrivalMs))
            throw new ArgumentException("Provide ordered arrival and departure times together.");
        if (position != null && (position.Latitude != null || position.Longitude != null)
            && !(position.Latitude is >= -90 and <= 90 && position.Longitude is >= -180 and <= 180))
            throw new ArgumentException("Provide both coordinates within the geographic bounds.");
        var proposedName = position?.Name?.Trim();
        if (proposedName != null && (position?.Latitude == null || proposedName.Length is < 1 or > 160 ||
            proposedName.Any(char.IsControl)))
            throw new ArgumentException("A proposed name requires a map position and a valid name.");
        await RouteTracks.Lock(c, tx);
        var focus = LocationSearch.IsVisitId(edit.VisitId) ? edit.VisitId : null;
        var report = await LocationTimeline.Read(edit.Day, focus, zone, false, false, false, c, tx, ct);
        var imported = report.Google.FirstOrDefault(row => row.Kind == "visit" && row.Id == edit.VisitId);
        var stop = report.PhoneActivity.FirstOrDefault(row => row.Kind == "stop" && row.Id == edit.VisitId);
        if (imported == null && stop == null) return Results.NotFound();
        var known = imported?.VisitName ?? stop?.VisitName;
        if (known?.Revision != edit.Revision)
            return Results.Conflict();
        if (proposedName != null && known?.ReuseName == true)
            throw new ArgumentException("Edit the saved place name separately from its position.");
        if (timing != null || position != null) name = proposedName ?? known?.Name;
        var arrival = timing == null ? known?.ArrivalMs : timing.ArrivalMs;
        var departure = timing == null ? known?.DepartureMs : timing.DepartureMs;
        var latitude = position == null ? known?.Position?.Latitude : position.Latitude;
        var longitude = position == null ? known?.Position?.Longitude : position.Longitude;
        var hasPosition = latitude != null || imported?.Latitude != null || stop?.Path.Count > 0;
        var supportedPlace = hasPosition || imported?.PlaceId != null;
        if (edit.ReuseName == true && (name == null || !supportedPlace))
            throw new ArgumentException("Reusing a place name requires a named visit with a known place or position.");
        var reuseName = name != null && supportedPlace && (edit.ReuseName ?? known?.ReuseName ?? false);
        if (edit.RadiusMeters != null && (!reuseName || !hasPosition))
            throw new ArgumentException("A saved place radius requires a reusable name and map position.");
        var radiusMeters = reuseName ? edit.RadiusMeters ?? known?.RadiusMeters ?? LocationPlaceNames.RadiusMeters
            : LocationPlaceNames.RadiusMeters;
        if (known != null && known.Name == name && known.ArrivalMs == arrival && known.DepartureMs == departure
            && known.Position?.Latitude == latitude && known.Position?.Longitude == longitude && known.ReuseName == reuseName
            && known.RadiusMeters == (reuseName ? radiusMeters : null))
            return Results.Ok(known);
        if (known == null && name == null && arrival == null && latitude == null) return Results.BadRequest();
        if (reuseName && known?.ReuseName != true &&
            await c.ExecuteScalarAsync<int>(new CommandDefinition("""
                SELECT count(*)::int FROM location_visit_names WHERE reuse_name
                """, transaction: tx, cancellationToken: ct)) >= LocationPlaceNames.MaximumPlaces)
            return Results.Conflict();
        if (arrival != null && await c.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (SELECT FROM erased_route_periods
                WHERE start_ms<greatest(@departure,@arrival+1) AND end_ms>@arrival)
            """, new { arrival, departure }, tx, cancellationToken: ct)))
            return Results.Conflict();

        var id = known == null ? Guid.NewGuid() : NameId(known.Id)!.Value;
        Guid? device = null;
        Guid? point = null;
        if (known == null && stop != null)
        {
            var parts = stop.Id.Split('-');
            device = Guid.ParseExact(parts[1], "N");
            point = Guid.ParseExact(parts[2], "N");
        }
        var revision = Guid.NewGuid();
        var args = new { id, name, revision, google = imported?.Id, device, point, arrival, departure, latitude, longitude, reuseName, radiusMeters,
            start = imported?.StartMs ?? stop!.StartMs, end = imported?.EndMs ?? stop!.EndMs };
        if (known == null)
            await c.ExecuteAsync(new CommandDefinition($"""
                INSERT INTO {Table} ({ReuseColumns})
                VALUES (@id,@google,@device,@point,@start,@end,@name,@revision,@arrival,@departure,@latitude,@longitude,@reuseName,@radiusMeters)
                """, args, tx, cancellationToken: ct));
        else
            await c.ExecuteAsync(new CommandDefinition($"""
                UPDATE {Table} SET name=@name,revision=@revision,start_ms=@start,end_ms=@end,
                    arrival_ms=@arrival,departure_ms=@departure,
                    corrected_latitude=@latitude,corrected_longitude=@longitude,
                    reuse_name=@reuseName,reuse_radius_meters=@radiusMeters WHERE id=@id
                """,
                args, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return Results.Ok(Display(id, name, revision, arrival, departure, latitude, longitude, reuseName, radiusMeters));
    }
}
