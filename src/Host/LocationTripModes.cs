using System.Text.Json.Serialization;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Life;

internal sealed record TripMode(string Id, string? Mode, Guid Revision);
internal sealed record TripModeEdit(DateOnly Day, string TripId, [property: JsonRequired] string? Mode, Guid? Revision);
internal sealed record TripModeRow(Guid Id, Guid DeviceId, Guid PointId, Guid EndPointId, long StartMs, long EndMs,
    string? Mode, Guid Revision)
{
    internal TripMode Value => new($"mode-{Id:N}", Mode, Revision);
}

internal static class LocationTripModes
{
    internal const string Table = "location_trip_modes";
    internal const string Columns = "id,google_id,device_id,point_id,end_point_id,start_ms,end_ms,mode,revision";
    const string Path = "/location-history/trip-mode";
    static readonly HashSet<string> Options = new(StringComparer.Ordinal)
    {
        "WALKING", "RUNNING", "CYCLING", "IN_PASSENGER_VEHICLE", "IN_BUS", "IN_TRAIN",
        "IN_SUBWAY", "IN_TRAM", "IN_FERRY", "FLYING", "UNKNOWN",
    };

    internal static bool IsSupported(string mode) => Options.Contains(mode);
    internal static string ImportedMode(string? mode) => mode switch
    {
        "ON_FOOT" => "WALKING",
        "IN_VEHICLE" => "VEHICLE",
        not null when IsSupported(mode) => mode,
        _ => "UNKNOWN",
    };
    internal static bool IsCorrectionId(string? value) => value is { Length: 37 } && value.StartsWith("mode-", StringComparison.Ordinal)
        && Guid.TryParseExact(value.AsSpan(5), "N", out _);

    internal static void Map(RouteGroupBuilder owner) =>
        owner.MapPost(Path, SaveOwner).WithMetadata(new RequestSizeLimitAttribute(4096))
            .Produces<TripMode>().Produces(400).Produces(404).Produces(409);

    internal static void MapMobile(RouteGroupBuilder phone) =>
        phone.MapPost(Path, SaveMobile).WithMetadata(new RequestSizeLimitAttribute(4096)).ExcludeFromDescription();

    internal static async Task<IReadOnlyList<TripModeRow>> PhoneModes(long start, long end, NpgsqlConnection c,
        NpgsqlTransaction tx, CancellationToken ct) => (await c.QueryAsync<TripModeRow>(new CommandDefinition($"""
            SELECT id,device_id AS DeviceId,point_id AS PointId,end_point_id AS EndPointId,
                start_ms AS StartMs,end_ms AS EndMs,mode,revision
            FROM {Table} WHERE point_id IS NOT NULL AND {LocationVisitNames.Range} && int8range(@start,@end,'[)')
            ORDER BY start_ms,id
            """, new { start, end }, tx, cancellationToken: ct))).AsList();

    static Task<IResult> SaveOwner(TripModeEdit edit, TimeZoneInfo zone, NpgsqlDataSource db, CancellationToken ct) =>
        Save(edit, null, zone, db, ct);

    static Task<IResult> SaveMobile(TripModeEdit edit, HttpContext context, TimeZoneInfo zone, NpgsqlDataSource db,
        CancellationToken ct) => Save(edit, context, zone, db, ct);

    static async Task<IResult> Save(TripModeEdit edit, HttpContext? phone, TimeZoneInfo zone, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        if (phone != null)
        {
            var grant = await MobileDevices.Access(phone, c, tx);
            if (grant == null) return Results.Unauthorized();
            if (!grant.LocationHistoryAccess || !grant.LocationCorrectionEdit) return Results.StatusCode(403);
        }
        if (string.IsNullOrEmpty(edit.TripId) || edit.TripId.Length > 80 || (edit.Mode != null && !IsSupported(edit.Mode)))
            throw new ArgumentException("Provide a trip and a supported travel mode.");
        await RouteTracks.Lock(c, tx);
        var report = await LocationTimeline.Read(edit.Day, null, zone, false, false, false, c, tx, ct);
        var imported = report.Google.FirstOrDefault(row => row.Kind == "trip" && row.Id == edit.TripId);
        var trip = report.PhoneActivity.FirstOrDefault(row => row.Kind == "trip" && row.Id == edit.TripId);
        if (imported == null && trip == null) return Results.NotFound();
        var known = imported?.TripMode ?? trip?.TripMode;
        if (known?.Revision != edit.Revision) return Results.Conflict();
        if (known != null && known.Mode == edit.Mode) return Results.Ok(known);
        if (known == null && edit.Mode == null) return Results.BadRequest();

        var id = known == null ? Guid.NewGuid() : Guid.ParseExact(known.Id.AsSpan(5), "N");
        Guid? device = null;
        Guid? point = null;
        if (known == null && trip != null)
        {
            var parts = trip.Id.Split('-');
            device = Guid.ParseExact(parts[1], "N");
            point = Guid.ParseExact(parts[2], "N");
        }
        var revision = Guid.NewGuid();
        var args = new { id, edit.Mode, revision, google = imported?.Id, device, point, endPoint = trip?.EndPointId,
            start = imported?.StartMs ?? trip!.StartMs, end = imported?.EndMs ?? trip!.EndMs };
        if (known == null)
            await c.ExecuteAsync(new CommandDefinition($"""
                INSERT INTO {Table} ({Columns}) VALUES (@id,@google,@device,@point,@endPoint,@start,@end,@mode,@revision)
                """, args, tx, cancellationToken: ct));
        else
            await c.ExecuteAsync(new CommandDefinition($"UPDATE {Table} SET mode=@mode,revision=@revision WHERE id=@id",
                args, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return Results.Ok(new TripMode($"mode-{id:N}", edit.Mode, revision));
    }
}
