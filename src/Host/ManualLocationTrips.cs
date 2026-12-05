using System.Text.Json.Serialization;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Life;

internal sealed record ManualLocationTrip(Guid Id, string Name, long StartMs, long EndMs,
    double Latitude, double Longitude, double EndLatitude, double EndLongitude, string? Mode,
    DateTime RecordedAt, Guid Revision);

internal sealed record ManualTripEdit(Guid Id, string Name, long StartMs, long EndMs,
    [property: JsonRequired] double Latitude, [property: JsonRequired] double Longitude,
    [property: JsonRequired] double EndLatitude, [property: JsonRequired] double EndLongitude,
    string? Mode = null, Guid? Revision = null);

internal static class ManualLocationTrips
{
    const string Route = "/location-history/manual-trips";
    const int MaxDayRows = 1_000;
    internal const string Table = "manual_location_trips";
    internal const string ErasedTable = "erased_manual_trips";
    internal const string Columns = "id,name,start_ms,end_ms,latitude,longitude,end_latitude,end_longitude,mode,recorded_at,revision";
    internal const string Range = "int8range(start_ms,end_ms,'[)')";
    internal const string ErasureKind = "manual-trip";
    const string Projection = """
        id,name,start_ms AS StartMs,end_ms AS EndMs,latitude,longitude,
        end_latitude AS EndLatitude,end_longitude AS EndLongitude,mode,recorded_at AS RecordedAt,revision
        """;

    internal static void Map(RouteGroupBuilder owner)
    {
        owner.MapPost(Route, SaveOwner).WithMetadata(new RequestSizeLimitAttribute(4096)).Produces<ManualLocationTrip>()
            .Produces(400).Produces(404).Produces(409).Produces(410);
        owner.MapDelete(Route + "/{id:guid}", EraseOwner).WithMatchHeader("Quoted revision of the manual trip being erased.")
            .Produces(204).Produces(404).Produces(412).Produces(428);
    }

    internal static void MapMobile(RouteGroupBuilder mobile)
    {
        mobile.MapPost(Route, SaveMobile).WithMetadata(new RequestSizeLimitAttribute(4096)).ExcludeFromDescription();
        mobile.MapDelete(Route + "/{id:guid}", EraseMobile).ExcludeFromDescription();
    }

    static Task<IResult> SaveOwner(ManualTripEdit input, NpgsqlDataSource db, CancellationToken ct) =>
        Save(input, null, db, ct);

    static Task<IResult> SaveMobile(ManualTripEdit input, HttpContext context, NpgsqlDataSource db, CancellationToken ct) =>
        Save(input, context, db, ct);

    static Task<IResult> EraseOwner(Guid id, HttpContext context, Privacy privacy, NpgsqlDataSource db, CancellationToken ct) =>
        Erase(id, context, false, privacy, db, ct);

    static Task<IResult> EraseMobile(Guid id, HttpContext context, Privacy privacy, NpgsqlDataSource db, CancellationToken ct) =>
        Erase(id, context, true, privacy, db, ct);

    static async Task<IResult?> Denied(HttpContext context, NpgsqlConnection c, NpgsqlTransaction tx)
    {
        var grant = await MobileDevices.Access(context, c, tx);
        if (grant == null) return Results.Unauthorized();
        return grant.LocationHistoryAccess && grant.LocationManualTripEdit ? null : Results.StatusCode(403);
    }

    internal static Guid? FocusId(string? key) => key is { Length: 44 } && key.StartsWith("manual-trip-", StringComparison.Ordinal)
        && Guid.TryParseExact(key.AsSpan(12), "N", out var id) ? id : null;

    internal static async Task<(IReadOnlyList<ManualLocationTrip> Trips, bool Truncated)> ReadDay(long start, long end,
        string? focus, NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct)
    {
        var trips = (await c.QueryAsync<ManualLocationTrip>(new CommandDefinition($"""
            SELECT {Projection} FROM {Table} WHERE {Range} && int8range(@start,@end,'[)')
            ORDER BY (id=@focus) DESC NULLS LAST,start_ms,id LIMIT @limit
            """, new { start, end, focus = FocusId(focus), limit = MaxDayRows + 1 }, tx, cancellationToken: ct))).AsList();
        return (trips.Take(MaxDayRows).ToArray(), trips.Count > MaxDayRows);
    }

    static async Task<IResult> Save(ManualTripEdit input, HttpContext? phone, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        if (phone != null && await Denied(phone, c, tx) is { } denied) return denied;
        var name = input.Name?.Trim();
        if (input.Id == Guid.Empty || name is null or { Length: 0 or > 160 } || name.Any(char.IsControl) ||
            input.StartMs < 0 || input.EndMs <= input.StartMs || input.EndMs >= 253370764800000L ||
            !(input.Latitude is >= -90 and <= 90 && input.Longitude is >= -180 and <= 180 &&
              input.EndLatitude is >= -90 and <= 90 && input.EndLongitude is >= -180 and <= 180) ||
            (input.Mode != null && !LocationTripModes.IsSupported(input.Mode)))
            throw new ArgumentException("Provide a trip name, two valid positions, ordered times and a supported travel mode.");

        await RouteTracks.Lock(c, tx);
        if (await c.ExecuteScalarAsync<bool>(new CommandDefinition($"SELECT EXISTS(SELECT FROM {ErasedTable} WHERE id=@Id)",
                new { input.Id }, tx, cancellationToken: ct)))
            return Results.StatusCode(410);
        if (await c.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT FROM erased_route_periods WHERE start_ms<@EndMs AND end_ms>@StartMs)
            """, input, tx, cancellationToken: ct)))
            return Results.Conflict();

        var current = await c.QuerySingleOrDefaultAsync<ManualLocationTrip>(new CommandDefinition(
            $"SELECT {Projection} FROM {Table} WHERE id=@Id", new { input.Id }, tx, cancellationToken: ct));
        if (current != null && current.Name == name && current.StartMs == input.StartMs && current.EndMs == input.EndMs &&
            current.Latitude == input.Latitude && current.Longitude == input.Longitude && current.EndLatitude == input.EndLatitude &&
            current.EndLongitude == input.EndLongitude && current.Mode == input.Mode)
            return Results.Ok(current);
        if (current?.Revision != input.Revision) return current == null ? Results.NotFound() : Results.Conflict();

        var saved = await c.QuerySingleAsync<ManualLocationTrip>(new CommandDefinition($"""
            INSERT INTO {Table}(id,name,start_ms,end_ms,latitude,longitude,end_latitude,end_longitude,mode,revision)
            VALUES(@Id,@name,@StartMs,@EndMs,@Latitude,@Longitude,@EndLatitude,@EndLongitude,@Mode,@revision)
            ON CONFLICT(id) DO UPDATE SET name=excluded.name,start_ms=excluded.start_ms,end_ms=excluded.end_ms,
                latitude=excluded.latitude,longitude=excluded.longitude,end_latitude=excluded.end_latitude,
                end_longitude=excluded.end_longitude,mode=excluded.mode,revision=excluded.revision
            RETURNING {Projection}
            """, new { input.Id, name, input.StartMs, input.EndMs, input.Latitude, input.Longitude,
                input.EndLatitude, input.EndLongitude, input.Mode, revision = Guid.NewGuid() }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return Results.Ok(saved);
    }

    static async Task<IResult> Erase(Guid id, HttpContext context, bool mobile, Privacy privacy, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        if (mobile && await Denied(context, c, tx) is { } denied) return denied;
        if (!ManualLocationVisits.TryReadRevision(context, out var revision))
            return Results.StatusCode(428);
        await RouteTracks.Lock(c, tx);
        var found = await c.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition(
            $"SELECT revision FROM {Table} WHERE id=@id", new { id }, tx, cancellationToken: ct));
        if (found == null) return Results.NotFound();
        if (found != revision) return Results.StatusCode(412);
        var marker = new Erasure(id, null, ErasureKind);
        await privacy.Record(marker);
        await Privacy.Apply(c, tx, marker);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }
}
