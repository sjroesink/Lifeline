using System.Text.Json.Serialization;
using Dapper;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Life;

internal sealed record VisitName(string Id, string? Name, Guid Revision);
internal sealed record VisitNameEdit(DateOnly Day, string VisitId, [property: JsonRequired] string? Name, Guid? Revision);
internal sealed record VisitNameRow(Guid Id, Guid DeviceId, Guid PointId, long StartMs, long EndMs,
    string? Name, Guid Revision, double Latitude, double Longitude)
{
    internal VisitName Value => LocationVisitNames.Display(Id, Name, Revision);
}

internal static class LocationVisitNames
{
    internal const string Table = "location_visit_names";
    internal const string Columns = "id,google_id,device_id,point_id,start_ms,end_ms,name,revision";
    internal const string Range = "int8range(start_ms,greatest(end_ms,start_ms+1),'[)')";
    const string Path = "/location-history/visit-name";

    internal static void Map(RouteGroupBuilder owner) =>
        owner.MapPost(Path, SaveOwner).WithMetadata(new RequestSizeLimitAttribute(4096))
            .Produces<VisitName>().Produces(400).Produces(404).Produces(409);

    internal static void MapMobile(RouteGroupBuilder phone) =>
        phone.MapPost(Path, SaveMobile).WithMetadata(new RequestSizeLimitAttribute(4096)).ExcludeFromDescription();

    internal static VisitName Display(Guid id, string? name, Guid revision) => new($"named-{id:N}", name, revision);
    internal static bool IsNameId(string? value) => NameId(value) != null;

    static Guid? NameId(string? value) => value is { Length: 38 } && value.StartsWith("named-", StringComparison.Ordinal)
        && Guid.TryParseExact(value.AsSpan(6), "N", out var id) ? id : null;

    internal static async Task<IReadOnlyList<VisitNameRow>> PhoneNames(long start, long end, NpgsqlConnection c,
        NpgsqlTransaction tx, CancellationToken ct) => (await c.QueryAsync<VisitNameRow>(new CommandDefinition($"""
            SELECT n.id, n.device_id AS DeviceId, n.point_id AS PointId, n.start_ms AS StartMs, n.end_ms AS EndMs,
                n.name,n.revision,p.latitude,p.longitude
            FROM {Table} n JOIN route_points p ON p.device_id=n.device_id AND p.id=n.point_id
            WHERE {Range} && int8range(@start,@end,'[)')
            ORDER BY n.start_ms,n.id
            """, new { start, end }, tx, cancellationToken: ct))).AsList();

    static Task<IResult> SaveOwner(VisitNameEdit edit, TimeZoneInfo zone, NpgsqlDataSource db, CancellationToken ct) =>
        Save(edit, null, zone, db, ct);

    static Task<IResult> SaveMobile(VisitNameEdit edit, HttpContext context, TimeZoneInfo zone, NpgsqlDataSource db,
        CancellationToken ct) => Save(edit, context, zone, db, ct);

    static async Task<IResult> Save(VisitNameEdit edit, HttpContext? phone, TimeZoneInfo zone, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var c = await db.OpenConnectionAsync(ct);
        await using var tx = await c.BeginTransactionAsync(ct);
        if (phone != null)
        {
            var grant = await MobileDevices.Access(phone, c, tx);
            if (grant == null) return Results.Unauthorized();
            if (!grant.LocationHistoryAccess || !grant.LocationNameEdit) return Results.StatusCode(403);
        }
        var name = edit.Name?.Trim();
        if (name?.Length > 160 || name?.Any(char.IsControl) == true || string.IsNullOrEmpty(edit.VisitId) || edit.VisitId.Length > 80)
            throw new ArgumentException("Provide a visit and a name of up to 160 characters.");
        if (name == "") name = null;
        await RouteTracks.Lock(c, tx);
        var report = await LocationTimeline.Read(edit.Day, null, zone, false, false, c, tx, ct);
        var imported = report.Google.FirstOrDefault(row => row.Kind == "visit" && row.Id == edit.VisitId);
        var stop = report.PhoneActivity.FirstOrDefault(row => row.Kind == "stop" && row.Id == edit.VisitId);
        if (imported == null && stop == null) return Results.NotFound();
        var known = imported?.VisitName ?? stop?.VisitName;
        if (known?.Revision != edit.Revision)
            return Results.Conflict();
        if (known != null && known.Name == name)
            return Results.Ok(known);
        if (known == null && name == null) return Results.BadRequest();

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
        var args = new { id, name, revision, google = imported?.Id, device, point,
            start = imported?.StartMs ?? stop!.StartMs, end = imported?.EndMs ?? stop!.EndMs };
        if (known == null)
            await c.ExecuteAsync(new CommandDefinition($"""
                INSERT INTO {Table} ({Columns}) VALUES (@id,@google,@device,@point,@start,@end,@name,@revision)
                """, args, tx, cancellationToken: ct));
        else
            await c.ExecuteAsync(new CommandDefinition($"""
                UPDATE {Table} SET name=@name,revision=@revision,start_ms=@start,end_ms=@end WHERE id=@id
                """,
                args, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return Results.Ok(Display(id, name, revision));
    }
}
