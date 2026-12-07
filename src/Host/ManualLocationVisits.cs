using Dapper;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Life;

internal sealed record ManualLocationVisit(Guid Id, string Name, long StartMs, long EndMs, double Latitude,
    double Longitude, DateTime RecordedAt, Guid Revision);
internal sealed record ManualVisitEdit(Guid Id, string Name, long StartMs, long EndMs, double Latitude, double Longitude,
    Guid? Revision = null);

internal static class ManualLocationVisits
{
    const string Route = "/location-history/manual-visits";
    const int MaxDayRows = 1_000;
    internal const string Table = "manual_location_visits";
    internal const string Columns = "id,name,start_ms,end_ms,latitude,longitude,recorded_at,revision";
    internal const string Range = "int8range(start_ms,greatest(end_ms,start_ms+1),'[)')";
    internal const string ErasureKind = "manual-visit";
    const string Projection = "id,name,start_ms AS StartMs,end_ms AS EndMs,latitude,longitude,recorded_at AS RecordedAt,revision";

    internal static void Map(RouteGroupBuilder owner)
    {
        owner.MapPost(Route, SaveOwner).WithMetadata(new RequestSizeLimitAttribute(4096)).Produces<ManualLocationVisit>()
            .Produces(400).Produces(404).Produces(409).Produces(410);
        owner.MapDelete(Route + "/{id:guid}", EraseOwner).WithMatchHeader("Quoted revision of the manual visit being erased.")
            .Produces(204).Produces(404).Produces(412).Produces(428);
    }

    internal static void MapMobile(RouteGroupBuilder mobile)
    {
        mobile.MapPost(Route, SaveMobile).WithMetadata(new RequestSizeLimitAttribute(4096)).ExcludeFromDescription();
        mobile.MapDelete(Route + "/{id:guid}", EraseMobile).ExcludeFromDescription();
    }

    static Task<IResult> SaveOwner(ManualVisitEdit input, NpgsqlDataSource db, CancellationToken ct) =>
        Save(input, null, db, ct);

    static Task<IResult> SaveMobile(ManualVisitEdit input, HttpContext phone, NpgsqlDataSource db, CancellationToken ct) =>
        Save(input, phone, db, ct);

    static Task<IResult> EraseOwner(Guid id, HttpContext context, Privacy privacy, NpgsqlDataSource db, CancellationToken ct) =>
        Erase(id, context, false, privacy, db, ct);

    static Task<IResult> EraseMobile(Guid id, HttpContext context, Privacy privacy, NpgsqlDataSource db, CancellationToken ct) =>
        Erase(id, context, true, privacy, db, ct);

    static async Task<IResult?> Denied(HttpContext context, NpgsqlConnection c, NpgsqlTransaction tx)
    {
        var grant = await MobileDevices.Access(context, c, tx);
        if (grant == null) return Results.Unauthorized();
        return grant.LocationHistoryAccess && grant.LocationManualEdit ? null : Results.StatusCode(403);
    }

    internal static Guid? FocusId(string? key) => key is { Length: 39 } && key.StartsWith("manual-", StringComparison.Ordinal)
        && Guid.TryParseExact(key.AsSpan(7), "N", out var id) ? id : null;

    internal static bool TryReadRevision(HttpContext context, out Guid revision)
    {
        var header = context.Request.Headers.IfMatch.ToString();
        revision = Guid.Empty;
        return header.Length == 38 && header[0] == '"' && header[^1] == '"' &&
            Guid.TryParseExact(header.AsSpan(1, 36), "D", out revision);
    }

    internal static async Task<(IReadOnlyList<ManualLocationVisit> Visits, bool Truncated)> ReadDay(long start, long end,
        string? focus, NpgsqlConnection c, NpgsqlTransaction tx, CancellationToken ct, int? newestLimit = null)
    {
        var size = newestLimit ?? MaxDayRows;
        var rows = await c.QueryAsync<ManualLocationVisit>(new CommandDefinition($"""
            SELECT {Projection} FROM {Table} WHERE {Range} && int8range(@start,@end,'[)')
            ORDER BY (id=@focus) DESC NULLS LAST,CASE WHEN @newest THEN start_ms END DESC NULLS LAST,start_ms,id LIMIT @limit
            """, new { start, end, focus = FocusId(focus), newest = newestLimit.HasValue, limit = size + 1 }, tx, cancellationToken: ct));
        var list = rows.AsList();
        return (list.Take(size).ToArray(), list.Count > size);
    }

    static async Task<IResult> Save(ManualVisitEdit input, HttpContext? phone, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        if (phone != null && await Denied(phone, c, tx) is { } denied) return denied;
        var name = input.Name?.Trim();
        if (input.Id == Guid.Empty || name is null or { Length: 0 or > 160 } || name.Any(char.IsControl) ||
            input.StartMs < 0 || input.EndMs < input.StartMs || input.EndMs >= 253370764800000L ||
            !(input.Latitude is >= -90 and <= 90 && input.Longitude is >= -180 and <= 180))
            throw new ArgumentException("Provide a name, coordinates and ordered visit times.");
        await RouteTracks.Lock(c, tx);
        if (await c.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS(SELECT FROM erased_manual_visits WHERE id=@Id)",
                new { input.Id }, tx, cancellationToken: ct)))
            return Results.StatusCode(410);
        if (await c.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT FROM erased_route_periods WHERE start_ms<greatest(@EndMs,@StartMs+1) AND end_ms>@StartMs)
            """, input, tx, cancellationToken: ct)))
            return Results.Conflict();
        var current = await c.QuerySingleOrDefaultAsync<ManualLocationVisit>(new CommandDefinition($"""
            SELECT {Projection} FROM {Table} WHERE id=@Id
            """, new { input.Id }, tx, cancellationToken: ct));
        if (current != null && current.Name == name && current.StartMs == input.StartMs && current.EndMs == input.EndMs &&
            current.Latitude == input.Latitude && current.Longitude == input.Longitude)
            return Results.Ok(current);
        if (current?.Revision != input.Revision) return current == null ? Results.NotFound() : Results.Conflict();

        var saved = await c.QuerySingleAsync<ManualLocationVisit>(new CommandDefinition($"""
            INSERT INTO {Table}(id,name,start_ms,end_ms,latitude,longitude,revision)
            VALUES(@Id,@name,@StartMs,@EndMs,@Latitude,@Longitude,@revision)
            ON CONFLICT(id) DO UPDATE SET name=excluded.name,start_ms=excluded.start_ms,end_ms=excluded.end_ms,
                latitude=excluded.latitude,longitude=excluded.longitude,revision=excluded.revision
            RETURNING {Projection}
            """, new { input.Id, name, input.StartMs, input.EndMs, input.Latitude, input.Longitude, revision = Guid.NewGuid() },
            tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return Results.Ok(saved);
    }

    static async Task<IResult> Erase(Guid id, HttpContext context, bool mobile, Privacy privacy, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        if (mobile && await Denied(context, c, tx) is { } denied) return denied;
        if (!TryReadRevision(context, out var revision))
            return Results.StatusCode(428);
        await RouteTracks.Lock(c, tx);
        var found = await c.QuerySingleOrDefaultAsync<Guid?>(new CommandDefinition($"SELECT revision FROM {Table} WHERE id=@id",
            new { id }, tx, cancellationToken: ct));
        if (found == null) return Results.NotFound();
        if (found != revision) return Results.StatusCode(412);
        var marker = new Erasure(id, null, ErasureKind);
        await privacy.Record(marker);
        await Privacy.Apply(c, tx, marker);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }
}
