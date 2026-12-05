using System.Security.Cryptography;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Life;

internal sealed record LocationSearchQuery(string Term, DateOnly? From = null, DateOnly? To = null,
    string? Cursor = null, bool IncludePhoneNames = false);
internal sealed record LocationSearchMatch(string Id, string Name, DateOnly Day, long StartMs, long EndMs);
internal sealed record LocationSearchPage(string Zone, IReadOnlyList<LocationSearchMatch> Visits, string? NextCursor);

internal static class LocationSearch
{
    const int PageSize = 25;
    const string Path = "/location-history/search";
    sealed record Row(string Id, string Name, long StartMs, long EndMs);
    sealed record Position(long StartMs, string Id);

    internal static void Map(RouteGroupBuilder owner) =>
        owner.MapPost(Path, Search).WithMetadata(new RequestSizeLimitAttribute(8192)).Produces(400);

    internal static void MapMobile(RouteGroupBuilder mobile) =>
        mobile.MapPost(Path, SearchMobile).WithMetadata(new RequestSizeLimitAttribute(8192)).ExcludeFromDescription();

    static async Task<LocationSearchPage> Search(LocationSearchQuery query, TimeZoneInfo zone,
        IDataProtectionProvider protection, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        return await Read(query, zone, protection, connection, null, ct);
    }

    static async Task<IResult> SearchMobile(LocationSearchQuery query, HttpContext context, TimeZoneInfo zone,
        IDataProtectionProvider protection, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var connection = await db.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var grant = await MobileDevices.Access(context, connection, tx);
        if (grant == null) return Results.Unauthorized();
        if (!grant.LocationHistoryAccess) return Results.StatusCode(403);
        var result = await Read(query, zone, protection, connection, tx, ct);
        await tx.CommitAsync(ct);
        return Results.Ok(result);
    }

    static async Task<LocationSearchPage> Read(LocationSearchQuery query, TimeZoneInfo zone,
        IDataProtectionProvider protection, NpgsqlConnection connection, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var term = query.Term?.Trim() ?? "";
        if (term.Length is < 1 or > 160 || term.Any(char.IsControl))
            throw new ArgumentException("Enter a place name of up to 160 characters.");
        var from = query.From ?? new DateOnly(1970, 1, 1);
        var to = query.To ?? new DateOnly(9998, 12, 31);
        var (start, end) = RouteTracks.Bounds(from, to, zone);

        var scope = JsonSerializer.Serialize(new { term, from, to, zone.Id, query.IncludePhoneNames });
        var protector = protection.CreateProtector("location-search-v1", scope);
        var position = query.Cursor == null ? null : Decode(protector, query.Cursor);
        var rows = (await connection.QueryAsync<Row>(new CommandDefinition($"""
            WITH in_scope AS ({GoogleTimelineImport.ScopedRecords}), matches AS (
                SELECT g.id,coalesce(n.name,g.place_name) AS name,
                    coalesce(n.arrival_ms,g.start_ms) AS start_ms,coalesce(n.departure_ms,g.end_ms) AS end_ms
                FROM in_scope g
                LEFT JOIN location_visit_names n ON n.google_id=g.id
                WHERE g.kind='visit' AND (n.arrival_ms IS NULL OR {LocationVisitNames.CorrectedRange} && int8range(@start,@end,'[)'))
                UNION ALL
                SELECT 'named-'||replace(id::text,'-',''),name,coalesce(arrival_ms,start_ms),coalesce(departure_ms,end_ms)
                FROM location_visit_names WHERE @includePhoneNames AND point_id IS NOT NULL AND name IS NOT NULL
                    AND (CASE WHEN arrival_ms IS NULL THEN {LocationVisitNames.Range}
                        ELSE {LocationVisitNames.CorrectedRange} END) && int8range(@start,@end,'[)')
            )
            SELECT id,name,start_ms AS StartMs,end_ms AS EndMs FROM matches
            WHERE strpos(lower(name),lower(@term)) > 0
                AND (CAST(@beforeMs AS bigint) IS NULL OR (start_ms,id) < (@beforeMs,@beforeId))
            ORDER BY start_ms DESC,id DESC LIMIT @limit
            """, new { term, start, end, beforeMs = position?.StartMs, beforeId = position?.Id,
                limit = PageSize + 1, query.IncludePhoneNames }, tx, cancellationToken: ct))).AsList();
        var matches = rows.Take(PageSize).Select(row =>
        {
            var insideRange = DateTimeOffset.FromUnixTimeMilliseconds(Math.Max(row.StartMs, start));
            var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(insideRange, zone).Date);
            return new LocationSearchMatch(row.Id, row.Name, day, row.StartMs, row.EndMs);
        }).ToArray();
        var cursor = rows.Count > PageSize
            ? protector.Protect(JsonSerializer.Serialize(new Position(matches[^1].StartMs, matches[^1].Id)))
            : null;
        return new(zone.Id, matches, cursor);
    }

    static Position Decode(IDataProtector protector, string cursor)
    {
        if (cursor.Length is > 0 and <= 4096)
        {
            try
            {
                var position = JsonSerializer.Deserialize<Position>(protector.Unprotect(cursor));
                if (position != null && position.StartMs >= 0 && (IsVisitId(position.Id) || LocationVisitNames.IsNameId(position.Id)))
                    return position;
            }
            catch (CryptographicException) { }
            catch (JsonException) { }
        }
        throw new ArgumentException("Invalid cursor for this place search.");
    }

    internal static bool IsVisitId(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
