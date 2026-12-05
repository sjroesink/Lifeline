using Dapper;
using Npgsql;

namespace Life;

internal static class GoogleTimelineErasure
{
    const string Route = "/location-history/google/records/{id}";
    internal const string Kind = "google-record";
    internal const string Table = "erased_google_timeline_records";

    internal static void Map(RouteGroupBuilder owner) =>
        owner.MapDelete(Route, EraseOwner).WithMatchHeader("Quoted record ID or current location correction revision.")
            .Produces(204).Produces(404).Produces(412).Produces(428);

    internal static void MapMobile(RouteGroupBuilder mobile) => mobile.MapDelete(Route, EraseMobile).ExcludeFromDescription();

    internal static Erasure Marker(string id) => new(Guid.Empty, null, Kind, RecordId: id);

    internal static bool IsFingerprint(string? id) => id is { Length: 64 } && id.All(ch => ch is >= '0' and <= '9' or >= 'A' and <= 'F');

    static Task<IResult> EraseOwner(string id, HttpContext context, Privacy privacy, NpgsqlDataSource db, CancellationToken ct) =>
        Erase(id, context, false, privacy, db, ct);

    static Task<IResult> EraseMobile(string id, HttpContext context, Privacy privacy, NpgsqlDataSource db, CancellationToken ct) =>
        Erase(id, context, true, privacy, db, ct);

    static async Task<IResult> Erase(string id, HttpContext context, bool mobile, Privacy privacy, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        if (mobile)
        {
            var grant = await MobileDevices.Access(context, connection, tx);
            if (grant == null) return Results.Unauthorized();
            if (!grant.LocationHistoryAccess || !grant.GoogleTimelineErase) return Results.StatusCode(403);
        }

        if (!IsFingerprint(id)) return Results.NotFound();
        var header = context.Request.Headers.IfMatch.ToString();
        if (header.Length is not (38 or 66) || header[0] != '"' || header[^1] != '"') return Results.StatusCode(428);
        await RouteTracks.Lock(connection, tx);
        var version = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition($"""
            SELECT coalesce(n.revision::text,m.revision::text,g.id) FROM {GoogleTimelineImport.Table} g
            LEFT JOIN location_visit_names n ON n.google_id=g.id
            LEFT JOIN location_trip_modes m ON m.google_id=g.id
            WHERE g.id=@id AND g.kind IN ('visit','trip')
            """, new { id }, tx, cancellationToken: ct));
        if (version == null)
            return await connection.ExecuteScalarAsync<bool>(new CommandDefinition($"SELECT EXISTS(SELECT FROM {Table} WHERE id=@id)",
                new { id }, tx, cancellationToken: ct)) ? Results.NoContent() : Results.NotFound();
        if (!header.AsSpan(1, header.Length - 2).Equals(version, StringComparison.OrdinalIgnoreCase))
            return Results.StatusCode(412);
        var marker = Marker(id);
        await privacy.Record(marker);
        await Privacy.Apply(connection, tx, marker);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }
}
